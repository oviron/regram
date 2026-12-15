#include "pch.h"
#include "WidgetView.h"
#if __has_include("WidgetView.g.cpp")
#include "WidgetView.g.cpp"
#endif

#include "GraphicsDevice.h"
#include "twidget/engine_platform.h"
#include "twidget/json.h"

#include <format>

using namespace winrt::Windows::Foundation;
using namespace winrt::Windows::Foundation::Collections;
using namespace winrt::GraphicsDirectX;
using namespace winrt::UIComposition;

namespace
{
    std::mutex s_resourcesLock;

    // Widgets are built one at a time. A list realizes several widgets at once, and building them side by
    // side made each boot slow enough for the sandbox to kill it on its query and wall-clock limits.
    std::mutex s_createLock;
    // Never freed: a widget may be built from them until the process ends.
    TgwResources* s_resources = nullptr;

    // The diagnostics worth counting, in the order Summary lists them.
    constexpr const char* s_diagnosticKinds[] = { "unsupported", "url-blocked", "renderer-violation", "renderer", "bridge-rejected", "activation-blocked", "storage-rejected", "data-rejected", "request-blocked" };

    std::string_view View(TgwBytes bytes)
    {
        return { reinterpret_cast<const char*>(bytes.data), bytes.size };
    }

    TgwBytes Bytes(std::string_view text)
    {
        return { reinterpret_cast<const uint8_t*>(text.data()), text.size() };
    }

    winrt::hstring Text(TgwBytes bytes)
    {
        return winrt::to_hstring(View(bytes));
    }

    // Nothing may be thrown into the engine.
    template <class Call>
    void Guard(Call&& call) noexcept
    {
        try
        {
            call();
        }
        catch (...)
        {
        }
    }

    ::Widgets::SurfaceRenderer* Renderer(void* renderer)
    {
        return static_cast<::Widgets::SurfaceRenderer*>(renderer);
    }

    // A handler that throws must not take the engine down with it.
    template <class Event, class... Args>
    void Raise(Event& event, Args&&... args)
    {
        try
        {
            event(std::forward<Args>(args)...);
        }
        catch (...)
        {
        }
    }
}

namespace winrt::Telegram::Native::Widgets::implementation
{
    void WidgetView::LoadResources(hstring const& directory)
    {
        static const TgwPlatform platform{ twidget::platform::threadCpuSeconds, twidget::platform::timeZoneOffset, twidget::platform::randomBytes };
        tgw_init(&platform);

        std::string error;
        auto resources = tgw_resources_load(Bytes(to_string(directory)), { &error, [](void* context, TgwBytes bytes) { static_cast<std::string*>(context)->append(View(bytes)); } });
        if (!resources)
        {
            throw hresult_error(E_FAIL, to_hstring(error));
        }

        std::lock_guard guard(s_resourcesLock);
        s_resources = resources;
    }

    WidgetView::WidgetView(Compositor const& compositor, array_view<uint8_t const> html, Telegram::Native::Widgets::WidgetTheme const& theme, Telegram::Native::Widgets::WidgetOptions const& options)
        : m_ui(UIDispatching::DispatcherQueue::GetForCurrentThread())
        , m_dpr(options.DevicePixelRatio())
    {
        const TgwResources* resources;
        {
            std::lock_guard guard(s_resourcesLock);
            resources = s_resources;
        }

        if (!resources)
        {
            throw hresult_illegal_method_call(L"LoadResources first");
        }

        auto device = ::Widgets::GraphicsDevice::Current().CompositionDevice(compositor);
        auto surface = device.CreateDrawingSurface({ 1, 1 }, DirectXPixelFormat::B8G8R8A8UIntNormalized, DirectXAlphaMode::Premultiplied);

        // The surface is in physical px and grows with the document; the brush maps it back to DIPs
        // from the top left corner instead of stretching it into whatever size the visual has.
        auto brush = compositor.CreateSurfaceBrush(surface);
        brush.Stretch(CompositionStretch::None);
        brush.HorizontalAlignmentRatio(0);
        brush.VerticalAlignmentRatio(0);
        brush.Scale({ float(1 / m_dpr), float(1 / m_dpr) });

        m_visual = compositor.CreateSpriteVisual();
        m_visual.Brush(brush);
        m_brush = brush;
        m_visual.RelativeSizeAdjustment({ 1, 1 });
        // Content past the bubble's height is hard-clipped, compositor layers included (docs/sdk-v1.md §5.6).
        m_visual.Clip(compositor.CreateInsetClip());

        // Intl from the system's ICU, in the chat's language when the widget names none.
        m_intl = std::make_unique<twidget::IcuIntl>(options.Locale().empty() ? std::string("en-US") : to_string(options.Locale()));

        EngineText text;
        auto engineOptions = get_self<WidgetOptions>(options)->ToEngine(text);
        engineOptions.html = { html.data(), html.size() };
        engineOptions.theme = get_self<WidgetTheme>(theme)->ToEngine(text);

        auto host = Host();
        m_widget = tgw_widget_create(resources, &engineOptions, &host);
        if (!m_widget)
        {
            throw hresult_error(E_FAIL);
        }

        m_handle->widget = m_widget;
    }

    WidgetView::~WidgetView()
    {
        Close();
    }

    TgwHost WidgetView::Host()
    {
        using Self = WidgetView*;
        TgwHost host{};
        host.context = this;
        host.renderer.create = [](void* context, int32_t dark, double width) { return Self(context)->CreateRenderer(dark, width); };
        host.renderer.connect = [](void* renderer, TgwLink* link) { Renderer(renderer)->connect(link); };
        host.renderer.load = [](void* renderer) { Guard([&] { Renderer(renderer)->load(); }); };
        host.renderer.send = [](void* renderer, TgwBytes json) { Guard([&] { Renderer(renderer)->send(View(json)); }); };
        host.renderer.set_theme = [](void* renderer, int32_t dark) { Guard([&] { Renderer(renderer)->setTheme(dark); }); };
        host.renderer.set_width = [](void* renderer, double width) { Guard([&] { Renderer(renderer)->setWidth(width); }); };
        host.renderer.destroy = [](void* renderer) { Guard([&] { Renderer(renderer)->destroy(); }); };
        host.renderer.release = [](void* context, void* renderer)
        {
            {
                std::lock_guard guard(Self(context)->m_lock);
                Self(context)->m_renderer = nullptr;
            }
            Guard([&] { delete Renderer(renderer); });
        };
        host.intl = [](void* context, TgwBytes request, TgwSink answer)
        {
            Guard([&]
            {
                if (auto json = twidget::Json::parse(std::string(View(request))))
                {
                    answer.put(answer.context, Bytes(Self(context)->m_intl->format(*json)));
                }
            });
        };
        host.log = [](void* context, TgwBytes level, TgwBytes text) { Guard([&] { Self(context)->OnLog(View(level), View(text)); }); };
        host.diag = [](void* context, TgwBytes kind, TgwBytes detail) { Guard([&] { Self(context)->OnDiag(View(kind), View(detail)); }); };
        host.stats = [](void* context, const TgwStats* stats) { Guard([&] { Self(context)->OnStats(*stats); }); };
        host.loaded = [](void* context)
        {
            std::lock_guard guard(Self(context)->m_diagnosticsLock);
            Self(context)->m_diagnostics.loadedMs = Self(context)->Elapsed();
        };
        host.rendered = [](void* context) { Guard([&] { Self(context)->OnRendered(); }); };
        host.died = [](void* context, TgwBytes reason) { Guard([&] { Self(context)->OnDied(View(reason)); }); };
        host.action = [](void* context, int32_t kind, TgwBytes url, TgwBytes hapticKind, TgwBytes hapticValue) { Guard([&] { Self(context)->OnAction(kind, url, hapticKind, hapticValue); }); };
        host.copy_text = [](void* context, TgwBytes text) { Guard([&] { Raise(Self(context)->m_copyTextRequested, *Self(context), Text(text)); }); };
        host.storage = [](void* context, TgwBytes area, const TgwPair* values, size_t count) { Guard([&] { Self(context)->OnStorage(area, values, count); }); };
        // Called before the ops of the same task, so the renderer has it when it paints their height.
        host.resize_anchor = [](void* context, int32_t bottom)
        {
            std::lock_guard guard(Self(context)->m_lock);
            if (auto renderer = Self(context)->m_renderer) renderer->setKeepsBottom(bottom);
        };
        host.watch_public_data = [](void* context, int32_t on)
        {
            Guard([&]
            {
                if (Self(context)->m_watchesPublicData.exchange(on) != bool(on)) Raise(Self(context)->m_changed, *Self(context), nullptr);
            });
        };
        host.request = [](void* context, int64_t id, TgwBytes data, int32_t wallet)
        {
            int32_t taken = 0;
            Guard([&] { taken = Self(context)->OnRequest(id, data, wallet); });
            return taken;
        };
        host.wallet = [](void* context, int64_t id, int32_t signData, TgwBytes json, TgwBytes data)
        {
            int32_t taken = 0;
            Guard([&] { taken = Self(context)->OnWallet(id, signData, json, data); });
            return taken;
        };
        return host;
    }

    void* WidgetView::CreateRenderer(bool dark, double width)
    {
        std::unique_ptr<::Widgets::SurfaceRenderer> renderer;
        Guard([&] { renderer = std::make_unique<::Widgets::SurfaceRenderer>(dark, width, m_dpr, m_brush, ContainerVisual(m_visual)); });
        if (!renderer)
        {
            return nullptr;
        }

        if (m_ui)
        {
            renderer->postToUi = [queue = m_ui](std::function<void()> install)
            {
                return queue.TryEnqueue(UIDispatching::DispatcherQueuePriority::High, [install = std::move(install)] { install(); });
            };
        }
        renderer->onPresented = [this](double height, bool keepsBottom)
        {
            m_keepsBottom = keepsBottom;
            m_height = height;
            Raise(m_changed, *this, nullptr);
        };
        renderer->onSettled = [this]
        {
            m_loaded = true;
            Raise(m_changed, *this, nullptr);
        };

        std::lock_guard guard(m_lock);
        renderer->setVisible(m_visible);
        m_renderer = renderer.get();
        return renderer.release();
    }

    void WidgetView::Create()
    {
        std::lock_guard create(s_createLock);
        {
            // Closed while waiting for its turn: nothing to build.
            std::lock_guard guard(m_lock);
            if (m_closing)
            {
                return;
            }
        }

        tgw_widget_start(m_widget);
    }

    void WidgetView::Close()
    {
        {
            std::lock_guard guard(m_lock);
            m_closing = true;
        }

        if (m_creator.joinable())
        {
            m_creator.join();
        }

        {
            std::lock_guard guard(m_handle->lock);
            m_handle->widget = nullptr;
        }

        TgwWidget* widget;
        {
            std::lock_guard guard(m_lock);
            widget = std::exchange(m_widget, nullptr);
        }

        // Joins the engine's threads, so nothing calls back after it: not under m_lock, which they may be waiting for.
        tgw_widget_free(widget);
    }

    double WidgetView::Elapsed() const
    {
        return std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - m_createdAt).count();
    }

    void WidgetView::OnLog(std::string_view level, std::string_view text)
    {
        if (level != "error")
        {
            return;
        }

        {
            std::lock_guard guard(m_diagnosticsLock);
            m_diagnostics.errors++;

            if (m_dead || !text.starts_with("Uncaught "))
            {
                return;
            }

            m_diagnostics.error = text;
            m_diagnostics.tasksAtError = m_diagnostics.stats.tasks;
        }

        Raise(m_changed, *this, nullptr);
    }

    void WidgetView::OnDiag(std::string_view kind, std::string_view detail)
    {
        if (std::find(std::begin(s_diagnosticKinds), std::end(s_diagnosticKinds), kind) == std::end(s_diagnosticKinds))
        {
            return;
        }

        std::lock_guard guard(m_diagnosticsLock);
        auto it = m_diagnostics.diags.find(kind);
        if (it == m_diagnostics.diags.end())
        {
            m_diagnostics.diags.emplace(kind, std::pair(1, std::string(detail.substr(0, 120))));
        }
        else
        {
            it->second.first++;
        }
    }

    void WidgetView::OnStats(const TgwStats& stats)
    {
        {
            std::lock_guard guard(m_diagnosticsLock);
            m_diagnostics.stats = stats;

            // An error stands until a later task completes without one.
            if (m_dead || m_diagnostics.error.empty() || stats.tasks <= int64_t(m_diagnostics.tasksAtError) + 1)
            {
                return;
            }

            m_diagnostics.error.clear();
        }

        Raise(m_changed, *this, nullptr);
    }

    // The bubble shows the stopped state.
    void WidgetView::OnDied(std::string_view reason)
    {
        {
            std::lock_guard guard(m_lock);
            if (m_closing)
            {
                return;
            }
        }

        {
            std::lock_guard guard(m_diagnosticsLock);
            m_diagnostics.error = std::format("dead: {}", reason);
            m_dead = true;
        }

        Raise(m_changed, *this, nullptr);
    }

    void WidgetView::OnRendered()
    {
        {
            std::lock_guard guard(m_diagnosticsLock);
            m_diagnostics.renderedMs = Elapsed();
        }

        std::lock_guard guard(m_lock);
        if (m_renderer)
        {
            m_renderer->settle();
        }
    }

    void WidgetView::OnAction(int32_t kind, TgwBytes url, TgwBytes hapticKind, TgwBytes hapticValue)
    {
        Telegram::Native::Widgets::WidgetAction args{};
        switch (kind)
        {
        case TGW_OPEN_LINK: args.Kind = WidgetActionKind::OpenLink; break;
        case TGW_OPEN_TELEGRAM_LINK: args.Kind = WidgetActionKind::OpenTelegramLink; break;
        case TGW_HAPTIC: args.Kind = WidgetActionKind::Haptic; break;
        default: args.Kind = WidgetActionKind::Ready; break;
        }

        args.Url = Text(url);
        args.HapticKind = Text(hapticKind);
        args.HapticValue = Text(hapticValue);
        Raise(m_actionRequested, *this, args);
    }

    void WidgetView::OnStorage(TgwBytes area, const TgwPair* values, size_t count)
    {
        // A lone surrogate arrives in its WTF-8 form, which UTF-16 cannot carry: it comes back as U+FFFD.
        auto map = single_threaded_map<hstring, hstring>();
        for (size_t i = 0; i < count; i++)
        {
            map.Insert(Text(values[i].key), Text(values[i].value));
        }

        Raise(m_storageCommitted, *this, make<WidgetStorageCommit>(Text(area), map.GetView()));
    }

    // A view nobody answers for refuses every request.
    bool WidgetView::OnRequest(int64_t id, TgwBytes data, bool wallet)
    {
        if (!m_requestReceived)
        {
            return false;
        }

        Raise(m_requestReceived, *this, make<WidgetRequest>(Text(data), wallet, Responder(id)));
        return true;
    }

    bool WidgetView::OnWallet(int64_t id, bool signData, TgwBytes json, TgwBytes data)
    {
        if (!m_walletRequested)
        {
            return false;
        }

        auto method = signData ? WidgetWalletMethod::SignData : WidgetWalletMethod::SendTransaction;
        Raise(m_walletRequested, *this, make<WidgetWalletCall>(method, Text(json), Text(data), Responder(id)));
        return true;
    }

    WidgetResponder::Respond WidgetView::Responder(int64_t id) const
    {
        return [handle = m_handle, id](int32_t failure, const std::string* result)
        {
            std::lock_guard guard(handle->lock);
            if (handle->widget)
            {
                tgw_widget_answer(handle->widget, id, failure, result ? Bytes(*result) : TgwBytes{});
            }
        };
    }

    hstring WidgetView::Error()
    {
        std::lock_guard guard(m_diagnosticsLock);
        return to_hstring(m_diagnostics.error);
    }

    hstring WidgetView::Summary()
    {
        Diagnostics d;
        {
            std::lock_guard guard(m_diagnosticsLock);
            d = m_diagnostics;
        }

        std::lock_guard guard(m_lock);
        if (m_closing)
        {
            return L"closed";
        }

        auto ms = [](double value) { return value > 0 ? std::format("{:.0f} ms", value) : std::string("-"); };

        std::string text = std::format("loaded {} | content {} | h {:.0f} | js {:.1f} ms, {} tasks | ops {} | queries {} | mem {:.1f} MB",
            ms(d.loadedMs), ms(d.renderedMs), m_height.load(), d.stats.js_ms, d.stats.tasks, d.stats.ops, d.stats.queries, d.stats.memory_bytes / 1048576.0);

        if (auto renderer = m_renderer)
        {
            text += std::format(" | paints {} ({:.1f} ms) | build {:.1f} ms, patched {}/{} | layers {}", renderer->paints(), renderer->lastPaintMs(),
                renderer->lastBuildMs(), renderer->patchedBuilds(), renderer->builds(), renderer->layers());
        }

        if (d.stats.throttled > 0)
        {
            text += std::format(" | throttled {}", d.stats.throttled);
        }

        if (d.errors > 0)
        {
            text += std::format(" | errors {}", d.errors);
        }

        for (const char* kind : s_diagnosticKinds)
        {
            auto it = d.diags.find(kind);
            if (it != d.diags.end())
            {
                auto const& [count, detail] = it->second;
                text += std::format(" | {} {}: {}", kind, count, detail);
            }
        }

        return to_hstring(text);
    }

    void WidgetView::Start()
    {
        if (!m_creator.joinable())
        {
            m_creator = std::thread([this] { Create(); });
        }
    }

    void WidgetView::SetTheme(Telegram::Native::Widgets::WidgetTheme const& theme)
    {
        EngineText text;
        auto value = get_self<WidgetTheme>(theme)->ToEngine(text);

        std::lock_guard guard(m_lock);
        if (m_widget) tgw_widget_set_theme(m_widget, &value);
    }

    void WidgetView::SetWidth(double width)
    {
        std::lock_guard guard(m_lock);
        if (m_widget) tgw_widget_set_width(m_widget, width);
    }

    void WidgetView::SetVisible(bool visible)
    {
        std::lock_guard guard(m_lock);
        m_visible = visible;
        if (m_widget) tgw_widget_set_visible(m_widget, visible);
        if (m_renderer) m_renderer->setVisible(visible);
    }

    void WidgetView::SetData(hstring const& chatData, hstring const& publicData)
    {
        // "" is how the bot clears a field, and none for the widget either way.
        EngineText text;
        auto chat = text.Optional(chatData);
        auto shared = text.Optional(publicData);

        std::lock_guard guard(m_lock);
        if (m_widget) tgw_widget_set_data(m_widget, chat, shared);
    }

    void WidgetView::SetContentSafeArea(Telegram::Native::Widgets::WidgetContentSafeArea const& area)
    {
        auto value = ToEngine(area);

        std::lock_guard guard(m_lock);
        if (m_widget) tgw_widget_set_safe_area(m_widget, &value);
    }

    int32_t WidgetView::Pointer(int32_t action, double x, double y, int32_t pointerId, bool primary, bool mouse, int32_t modifiers, int32_t button)
    {
        std::lock_guard guard(m_lock);
        return m_renderer ? m_renderer->touch(action, x, y, pointerId, primary, mouse, modifiers, button) : -1;
    }

    void WidgetView::Hover(int32_t action, double x, double y, int32_t modifiers)
    {
        std::lock_guard guard(m_lock);
        if (m_renderer) m_renderer->hover(action, x, y, modifiers);
    }

    hstring WidgetView::SelectedText()
    {
        std::lock_guard guard(m_lock);
        return m_renderer ? to_hstring(m_renderer->selectedText()) : hstring();
    }

    bool WidgetView::ClearSelection()
    {
        std::lock_guard guard(m_lock);
        return m_renderer && m_renderer->clearSelection();
    }

    event_token WidgetView::Changed(TypedEventHandler<Telegram::Native::Widgets::WidgetView, IInspectable> const& handler)
    {
        return m_changed.add(handler);
    }

    void WidgetView::Changed(event_token const& token) noexcept
    {
        m_changed.remove(token);
    }

    event_token WidgetView::ActionRequested(TypedEventHandler<Telegram::Native::Widgets::WidgetView, Telegram::Native::Widgets::WidgetAction> const& handler)
    {
        return m_actionRequested.add(handler);
    }

    void WidgetView::ActionRequested(event_token const& token) noexcept
    {
        m_actionRequested.remove(token);
    }

    event_token WidgetView::StorageCommitted(TypedEventHandler<Telegram::Native::Widgets::WidgetView, Telegram::Native::Widgets::WidgetStorageCommit> const& handler)
    {
        return m_storageCommitted.add(handler);
    }

    void WidgetView::StorageCommitted(event_token const& token) noexcept
    {
        m_storageCommitted.remove(token);
    }

    event_token WidgetView::RequestReceived(TypedEventHandler<Telegram::Native::Widgets::WidgetView, Telegram::Native::Widgets::WidgetRequest> const& handler)
    {
        return m_requestReceived.add(handler);
    }

    void WidgetView::RequestReceived(event_token const& token) noexcept
    {
        m_requestReceived.remove(token);
    }

    event_token WidgetView::WalletRequested(TypedEventHandler<Telegram::Native::Widgets::WidgetView, Telegram::Native::Widgets::WidgetWalletCall> const& handler)
    {
        return m_walletRequested.add(handler);
    }

    void WidgetView::WalletRequested(event_token const& token) noexcept
    {
        m_walletRequested.remove(token);
    }

    event_token WidgetView::CopyTextRequested(TypedEventHandler<Telegram::Native::Widgets::WidgetView, hstring> const& handler)
    {
        return m_copyTextRequested.add(handler);
    }

    void WidgetView::CopyTextRequested(event_token const& token) noexcept
    {
        m_copyTextRequested.remove(token);
    }
}
