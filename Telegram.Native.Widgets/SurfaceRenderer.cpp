#include "pch.h"
#include "SurfaceRenderer.h"

#include "GraphicsDevice.h"
#include "wire.h"

#include <format>
#include <set>

using namespace winrt::UIComposition;

namespace Widgets
{
    namespace
    {
        constexpr double kTickSeconds = 1.0 / 60;
        // A compositor clock that stops ticking holds a tick no longer than the system timer's rounding would.
        constexpr DWORD kClockTimeoutMs = 17;
        constexpr uint32_t kSurfaceStep = 128;  // physical px
        constexpr uint32_t kSurfaceSlack = 384;
        // How long a frame of a new height waits for the UI thread before it goes up from the clock thread.
        constexpr auto kPresentTimeout = std::chrono::milliseconds(50);

        std::string_view View(TgwBytes bytes)
        {
            return { reinterpret_cast<const char*>(bytes.data), bytes.size };
        }

        std::string String(TgwBytes bytes)
        {
            return std::string(View(bytes));
        }

        TgwBytes Bytes(std::string_view text)
        {
            return { reinterpret_cast<const uint8_t*>(text.data()), text.size() };
        }

        // Appends to a std::string.
        TgwSink Sink(std::string& out)
        {
            return { &out, [](void* context, TgwBytes bytes) { static_cast<std::string*>(context)->append(View(bytes)); } };
        }

        double nowMs()
        {
            return tgw_clock() * 1000;
        }

        // The engine calls these from Rust, which an exception must not reach.
        template <class R, class Call> R Guard(R fallback, Call&& call) noexcept
        {
            try
            {
                return call();
            }
            catch (...)
            {
                return fallback;
            }
        }

        twlite::D2DBackend& Backend(void* context)
        {
            return *static_cast<twlite::D2DBackend*>(context);
        }
    }

    TgwBackend SurfaceRenderer::backend(twlite::D2DBackend* self)
    {
        TgwBackend backend{};
        backend.context = self;
        backend.create_font = [](void* context, TgwBytes families, float size, int32_t weight, int32_t italic, TgwBytes features, TgwFontMetrics* metrics)
        {
            return Guard(0, [&]
            {
                twlite::FontMetrics m;
                int font = Backend(context).create_font(String(families), size, weight, italic != 0, String(features), m);
                *metrics = { m.ascent, m.descent, m.height, m.x_height, m.zero_width, m.em_ascent, m.em_descent };
                return font;
            });
        };
        backend.delete_font = [](void* context, int32_t font)
        {
            Guard(0, [&] { Backend(context).delete_font(font); return 0; });
        };
        backend.text_width = [](void* context, int32_t font, TgwBytes text)
        {
            return Guard(0.0f, [&] { return Backend(context).text_width(font, String(text)); });
        };
        backend.load_image = [](void* context, int32_t id, TgwBytes url, float* width, float* height)
        {
            return Guard(0, [&] { return Backend(context).load_image(id, String(url), *width, *height) ? 1 : 0; });
        };
        backend.canvas_run = [](void* context, int32_t id, int32_t width, int32_t height, TgwBytes batch)
        {
            Guard(0, [&]
            {
                std::vector<twlite::CanvasOp> ops;
                if (twlite::wire::decode(View(batch), {}, ops)) Backend(context).canvas_run(id, width, height, ops);
                return 0;
            });
        };
        backend.canvas_read = [](void* context, int32_t id, int32_t x, int32_t y, int32_t width, int32_t height, TgwSink pixels)
        {
            return Guard(0, [&]
            {
                std::vector<uint8_t> rgba;
                if (!Backend(context).canvas_read(id, x, y, width, height, rgba)) return 0;
                pixels.put(pixels.context, { rgba.data(), rgba.size() });
                return 1;
            });
        };
        backend.canvas_release = [](void* context, int32_t id)
        {
            Guard(0, [&] { Backend(context).canvas_release(id); return 0; });
        };
        return backend;
    }

    SurfaceRenderer::SurfaceRenderer(bool dark, double width, double dpr, CompositionSurfaceBrush brush, ContainerVisual root)
        : m_dpr(dpr)
        , m_backend(GraphicsDevice::Current().D2DDevice(), GraphicsDevice::Current().DWrite(), GraphicsDevice::Current().Wic())
        , m_brush(std::move(brush))
        , m_surface(m_brush.Surface().as<CompositionDrawingSurface>())
        , m_root(std::move(root))
    {
        m_interop = m_surface.as<winrt::UICompositionInterop::ICompositionDrawingSurfaceInterop>();
        if (m_root)
        {
            // A layer moves on its own and must not leave the bubble.
            m_root.Clip(m_root.Compositor().CreateInsetClip());
        }

        auto calls = backend(&m_backend);
        m_document = tgw_document_create(width, dpr, dark, m_root != nullptr, &calls);
        if (!m_document)
        {
            throw winrt::hresult_error(E_FAIL);
        }

        m_clock = std::thread([this] { clockLoop(); });
    }

    SurfaceRenderer::~SurfaceRenderer()
    {
        destroy();
        tgw_link_free(m_link);
    }

    void SurfaceRenderer::connect(TgwLink* link)
    {
        m_link = link;
    }

    void SurfaceRenderer::load()
    {
        dispatch({ { {}, "{\"type\":\"ready\"}" } });
        schedulePaint();
    }

    void SurfaceRenderer::send(std::string_view json)
    {
        if (json.starts_with("{\"type\":\"requestFrame\""))
        {
            requestFrame();
            return;
        }

        if (json.starts_with("{\"type\":\"frozen\""))
        {
            std::lock_guard l(m_clockMutex);
            m_frozen = true;
        }

        run([&](const TgwOutput& output, TgwState& state)
        {
            tgw_document_receive(m_document, Bytes(json), &output, &state);
            m_lastBuildMs = state.parse_ms;
            m_builds = state.builds;
            m_patched = state.patched;
        });
    }

    template <class Call> std::optional<TgwState> SurfaceRenderer::call(Call&& call)
    {
        std::vector<Output> said;
        TgwState state{};
        {
            std::lock_guard l(m_mutex);
            if (m_destroyed) return std::nullopt;

            TgwOutput output{ &said,
                [](void* context, TgwBytes json) { static_cast<std::vector<Output>*>(context)->push_back({ {}, String(json) }); },
                [](void* context, TgwBytes kind, TgwBytes detail) { static_cast<std::vector<Output>*>(context)->push_back({ String(kind), String(detail) }); } };
            call(output, state);
        }

        dispatch(said);
        setWake(state.next_tick);
        return state;
    }

    template <class Call> void SurfaceRenderer::run(Call&& call)
    {
        if (auto state = this->call(std::forward<Call>(call)))
        {
            setTicking(state->ticking);
            if (state->dirty) schedulePaint();
        }
    }

    void SurfaceRenderer::setWake(double seconds)
    {
        {
            std::lock_guard l(m_clockMutex);
            if (!std::isfinite(seconds))
            {
                m_wakeAt.reset();
                return;
            }
            // At least a frame away: a wake-up that is already due waits for the next tick anyway.
            m_wakeAt = std::chrono::steady_clock::now() + std::chrono::duration_cast<std::chrono::steady_clock::duration>(std::chrono::duration<double>(std::max(seconds, kTickSeconds)));
        }
        m_clockCv.notify_all();
    }

    void SurfaceRenderer::setTheme(bool dark)
    {
        run([&](const TgwOutput& output, TgwState& state) { tgw_document_set_theme(m_document, dark, &output, &state); });
    }

    void SurfaceRenderer::setWidth(double width)
    {
        run([&](const TgwOutput& output, TgwState& state) { tgw_document_set_width(m_document, width, &output, &state); });
    }

    int SurfaceRenderer::touch(int action, double x, double y, int pointer, bool primary, bool mouse, int modifiers, int button)
    {
        int claim = -1;
        run([&](const TgwOutput& output, TgwState& state)
        {
            claim = tgw_document_touch(m_document, action, x, y, pointer, primary, mouse, modifiers, button, &output, &state);
        });
        return claim;
    }

    std::string SurfaceRenderer::selectedText()
    {
        std::string text;
        std::lock_guard l(m_mutex);
        if (!m_destroyed) tgw_document_selected_text(m_document, Sink(text));
        return text;
    }

    bool SurfaceRenderer::clearSelection()
    {
        bool had = false;
        run([&](const TgwOutput& output, TgwState& state) { had = tgw_document_clear_selection(m_document, &output, &state); });
        return had;
    }

    void SurfaceRenderer::hover(int action, double x, double y, int modifiers)
    {
        run([&](const TgwOutput& output, TgwState& state) { tgw_document_hover(m_document, action, x, y, modifiers, &output, &state); });
    }

    void SurfaceRenderer::setVisible(bool visible)
    {
        {
            std::lock_guard l(m_clockMutex);
            m_visible = visible;
        }
        m_clockCv.notify_all();
    }

    void SurfaceRenderer::setTicking(bool ticking)
    {
        {
            std::lock_guard l(m_clockMutex);
            if (m_ticking == ticking) return;
            m_ticking = ticking;
        }
        if (ticking) m_clockCv.notify_all();
    }

    void SurfaceRenderer::destroy()
    {
        {
            std::lock_guard l(m_clockMutex);
            if (m_stopClock) return;
            m_stopClock = true;
        }

        SetEvent(m_stopEvent.get());
        m_clockCv.notify_all();
        if (m_clock.joinable()) m_clock.join();

        std::lock_guard l(m_mutex);
        m_destroyed = true;
        tgw_document_free(m_document);
        m_document = nullptr;
        for (auto& [id, layer] : m_layers)
        {
            if (layer.clipVisual) m_root.Children().Remove(layer.clipVisual);
            else if (layer.visual) m_root.Children().Remove(layer.visual);
        }
        m_layers.clear();
    }

    void SurfaceRenderer::dispatch(const std::vector<Output>& output)
    {
        const TgwLink* link = m_link;
        if (!link) return;
        for (const Output& said : output)
        {
            if (said.kind.empty()) tgw_link_message(link, Bytes(said.text));
            else tgw_link_diag(link, Bytes(said.kind), Bytes(said.text));
        }
    }

    void SurfaceRenderer::settle()
    {
        {
            std::lock_guard l(m_mutex);
            if (m_destroyed || m_settleAsked) return;
            m_settleAsked = true;
            m_settling = true;
        }

        // Nothing may be dirty by now: the frame with the ops can already be up, and this one shows the same.
        schedulePaint();
    }

    void SurfaceRenderer::paint()
    {
        bool settling;
        {
            std::lock_guard l(m_mutex);
            if (m_destroyed) return;
            settling = std::exchange(m_settling, false);
        }

        draw();

        // Also after a draw that failed or had no size: the frame on screen is the last there will be for these ops.
        if (settling && onSettled) onSettled();
    }

    void SurfaceRenderer::draw()
    {
        std::unique_lock l(m_mutex);
        if (m_destroyed) return;

        TgwState state{};
        tgw_document_state(m_document, &state);
        uint32_t w = state.width;
        uint32_t h = state.height;
        if (w == 0 || h == 0) return;

        double cssHeight = state.viewport_height;
        std::optional<Presentation> presentation;
        if (postToUi && cssHeight != m_presentedHeight)
        {
            presentation.emplace();
            presentation->cssHeight = cssHeight;
            presentation->keepsBottom = m_keepsBottom;
        }

        double t0 = nowMs();
        std::string bytes;
        uint64_t version = tgw_document_paint(m_document, Sink(bytes));
        twlite::DisplayList list;
        // Nothing to decode: the document failed, and the frame on screen stays.
        if (!twlite::wire::decode(bytes, {}, list)) return;

        std::lock_guard draw(GraphicsDevice::Current().DrawLock());

        try
        {
            // Resizing a surface in place empties it, and Composition can show it empty before the
            // draw lands: a new size is drawn into a new surface, which the brush takes once complete.
            // The height grows in steps and shrinks only past a slack, so a height transition rarely
            // needs one; the brush draws from the top left and the visual clips the rest.
            CompositionDrawingSurface replacement{ nullptr };
            auto interop = m_interop;
            if (presentation)
            {
                // The surface on screen keeps the old frame until the UI thread swaps this one in.
                if (m_spare && w == m_spareWidth && h <= m_spareHeight && h + kSurfaceSlack >= m_spareHeight)
                {
                    presentation->surface = m_spare;
                    presentation->width = m_spareWidth;
                    presentation->height = m_spareHeight;
                }
                else
                {
                    uint32_t height = (h + kSurfaceStep - 1) / kSurfaceStep * kSurfaceStep;
                    presentation->surface = GraphicsDevice::Current().CompositionDevice(m_brush.Compositor()).CreateDrawingSurface({ float(w), float(height) },
                        winrt::GraphicsDirectX::DirectXPixelFormat::B8G8R8A8UIntNormalized, winrt::GraphicsDirectX::DirectXAlphaMode::Premultiplied);
                    presentation->width = w;
                    presentation->height = height;
                }
                presentation->interop = presentation->surface.as<winrt::UICompositionInterop::ICompositionDrawingSurfaceInterop>();
                interop = presentation->interop;
            }
            else if (w != m_surfaceWidth || h > m_surfaceHeight || h + kSurfaceSlack < m_surfaceHeight)
            {
                uint32_t height = (h + kSurfaceStep - 1) / kSurfaceStep * kSurfaceStep;
                replacement = GraphicsDevice::Current().CompositionDevice(m_brush.Compositor()).CreateDrawingSurface({ float(w), float(height) },
                    winrt::GraphicsDirectX::DirectXPixelFormat::B8G8R8A8UIntNormalized, winrt::GraphicsDirectX::DirectXAlphaMode::Premultiplied);
                interop = replacement.as<winrt::UICompositionInterop::ICompositionDrawingSurfaceInterop>();
                m_surfaceWidth = w;
                m_surfaceHeight = height;
            }

            // Layers that appear draw before the document drops their elements, and layers that go
            // after it draws them again: Composition may show any step on its own, and none of them
            // may leave a hole.
            bool recompose = m_root && version != m_compositionVersion;
            std::vector<twlite::Layer> layers;
            if (recompose)
            {
                layers = layersOf();
                applyComposition(layers);
            }

            winrt::com_ptr<ID2D1DeviceContext> ctx;
            POINT offset;
            winrt::check_hresult(interop->BeginDraw(nullptr, __uuidof(ID2D1DeviceContext), ctx.put_void(), &offset));

            // Transparent target: ClearType needs an opaque one.
            ctx->Clear(D2D1::ColorF(0, 0));
            ctx->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
            ctx->SetTransform(D2D1::Matrix3x2F::Scale(float(m_dpr), float(m_dpr)) * D2D1::Matrix3x2F::Translation(float(offset.x), float(offset.y)));

            m_backend.paint(list, ctx.get());

            winrt::check_hresult(interop->EndDraw());
            if (replacement)
            {
                m_brush.Surface(replacement);
                m_surface = replacement;
                m_interop = interop;
            }

            if (recompose)
            {
                pruneLayers(layers);
                m_compositionVersion = version;
            }
        }
        catch (winrt::hresult_error const& e)
        {
            dispatch({ { "renderer", std::format("paint failed: 0x{:08X}", uint32_t(e.code().value)) } });
            return;
        }

        m_lastPaintMs = nowMs() - t0;
        m_paints++;

        if (presentation)
        {
            l.unlock();
            present(std::move(*presentation));
        }
    }

    // On the clock thread, outside m_mutex: the UI thread's install may call back into the renderer.
    void SurfaceRenderer::present(Presentation frame)
    {
        struct Handoff
        {
            std::mutex lock;
            std::condition_variable done;
            bool installed = false;
            bool cancelled = false;
        };
        auto handoff = std::make_shared<Handoff>();
        // Whichever runs first installs the frame: the UI thread, or this one once the wait is over. A
        // late UI install finds the handoff cancelled and touches nothing, `this` included.
        bool posted = postToUi([this, handoff, frame]
        {
            std::lock_guard guard(handoff->lock);
            if (handoff->cancelled) return;
            install(frame);
            if (onPresented) onPresented(frame.cssHeight, frame.keepsBottom);
            handoff->installed = true;
            handoff->done.notify_all();
        });

        {
            std::unique_lock guard(handoff->lock);
            if (posted && handoff->done.wait_for(guard, kPresentTimeout, [&] { return handoff->installed; }))
            {
                return;
            }
            handoff->cancelled = true;
            install(frame);
        }
        if (onPresented) onPresented(frame.cssHeight, frame.keepsBottom);
    }

    void SurfaceRenderer::install(const Presentation& frame)
    {
        m_brush.Surface(frame.surface);
        if (frame.surface != m_surface)
        {
            m_spare = m_surface;
            m_spareWidth = m_surfaceWidth;
            m_spareHeight = m_surfaceHeight;
        }
        m_surface = frame.surface;
        m_interop = frame.interop;
        m_surfaceWidth = frame.width;
        m_surfaceHeight = frame.height;
        m_presentedHeight = frame.cssHeight;
    }

    std::vector<twlite::Layer> SurfaceRenderer::layersOf() const
    {
        std::vector<twlite::Layer> layers;
        tgw_document_layers(m_document, &layers, [](void* context, const TgwLayer* source)
        {
            auto& layer = static_cast<std::vector<twlite::Layer>*>(context)->emplace_back();
            auto rect = [](const float* r) { return twlite::Rect{ r[0], r[1], r[2], r[3] }; };
            const float* q = source->clip_radii;
            layer.id = source->id;
            layer.parent = source->parent;
            layer.bounds = rect(source->bounds);
            layer.content_version = source->content_version;
            layer.raster_scale = source->raster_scale;
            layer.has_clip = source->has_clip;
            layer.clip = rect(source->clip);
            layer.clip_radii = { q[0], q[1], q[2], q[3], q[4], q[5], q[6], q[7] };
            layer.track_version = source->track_version;
            layer.track.start = source->track_start;
            layer.track.duration = source->track_duration;
            layer.track.repeat = source->track_repeat;
            layer.track.keys.reserve(source->key_count);
            for (size_t i = 0; i < source->key_count; i++)
            {
                const TgwLayerKey& key = source->keys[i];
                const float* m = key.matrix;
                layer.track.keys.push_back({ key.t, { m[0], m[1], m[2], m[3], m[4], m[5] }, key.opacity });
            }
        });
        return layers;
    }

    // Under m_mutex and the draw lock, on the clock thread: composition objects are agile.
    void SurfaceRenderer::applyComposition(const std::vector<twlite::Layer>& layers)
    {
        auto compositor = m_root.Compositor();
        for (const twlite::Layer& source : layers)
        {
            LayerVisual& layer = m_layers[source.id];
            bool fresh = !layer.visual;
            if (fresh)
            {
                layer.visual = compositor.CreateSpriteVisual();
                layer.props = compositor.CreatePropertySet();
                layer.props.InsertVector4(L"M", { 1, 0, 0, 1 });
                layer.props.InsertVector2(L"T", { 0, 0 });
                auto matrix = compositor.CreateExpressionAnimation(L"Matrix4x4(p.M.X, p.M.Y, 0, 0, p.M.Z, p.M.W, 0, 0, 0, 0, 1, 0, p.T.X, p.T.Y, 0, 1)");
                matrix.SetReferenceParameter(L"p", layer.props);
                layer.visual.StartAnimation(L"TransformMatrix", matrix);
            }

            bool sameClip = !fresh && layer.hasClip == source.has_clip && std::memcmp(&layer.clip, &source.clip, sizeof(twlite::Rect)) == 0 &&
                            std::memcmp(&layer.clipRadii, &source.clip_radii, sizeof(twlite::Radii)) == 0;
            if (!sameClip)
            {
                layer.hasClip = source.has_clip;
                layer.clip = source.clip;
                layer.clipRadii = source.clip_radii;
                if (layer.clipVisual)
                {
                    layer.clipVisual.Children().RemoveAll();
                    m_root.Children().Remove(layer.clipVisual);
                    layer.clipVisual = nullptr;
                }
                else if (!fresh)
                {
                    m_root.Children().Remove(layer.visual);
                }
                if (source.has_clip)
                {
                    // Composition's rounded rectangle has one radius for every corner: uneven radii clip square.
                    const twlite::Radii& r = source.clip_radii;
                    bool even = r.tlx == r.trx && r.tlx == r.brx && r.tlx == r.blx && r.tly == r.try_ && r.tly == r.bry && r.tly == r.bly;
                    auto shape = compositor.CreateRoundedRectangleGeometry();
                    shape.Offset({ source.clip.x, source.clip.y });
                    shape.Size({ source.clip.w, source.clip.h });
                    shape.CornerRadius(even ? winrt::Windows::Foundation::Numerics::float2{ r.tlx, r.tly } : winrt::Windows::Foundation::Numerics::float2{ 0, 0 });
                    layer.clipVisual = compositor.CreateContainerVisual();
                    layer.clipVisual.Clip(compositor.CreateGeometricClip(shape));
                    layer.clipVisual.Children().InsertAtTop(layer.visual);
                }
            }

            bool sameRaster = !fresh && std::memcmp(&layer.bounds, &source.bounds, sizeof(twlite::Rect)) == 0 && layer.rasterScale == source.raster_scale;
            if (!sameRaster || layer.contentVersion != source.content_version)
            {
                if (!drawLayer(layer, source)) continue;
            }
            if (!sameRaster || layer.trackVersion != source.track_version)
            {
                startTrack(layer, source);
            }
        }

        // Paint order, bottom first, above the document's own surface (the root's brush).
        for (const twlite::Layer& source : layers)
        {
            auto it = m_layers.find(source.id);
            if (it == m_layers.end()) continue;
            winrt::UIComposition::Visual top = it->second.clipVisual ? winrt::UIComposition::Visual(it->second.clipVisual) : it->second.visual;
            if (top.Parent()) m_root.Children().Remove(top);
            m_root.Children().InsertAtTop(top);
        }
    }

    void SurfaceRenderer::pruneLayers(const std::vector<twlite::Layer>& layers)
    {
        std::set<int64_t> alive;
        for (const twlite::Layer& source : layers) alive.insert(source.id);
        for (auto it = m_layers.begin(); it != m_layers.end();)
        {
            if (alive.count(it->first))
            {
                ++it;
                continue;
            }
            if (it->second.clipVisual) m_root.Children().Remove(it->second.clipVisual);
            else if (it->second.visual) m_root.Children().Remove(it->second.visual);
            it = m_layers.erase(it);
        }
        m_layerCount = int(m_layers.size());
    }

    bool SurfaceRenderer::drawLayer(LayerVisual& layer, const twlite::Layer& source)
    {
        float scale = float(m_dpr) * source.raster_scale;
        LONG pw = LONG(std::ceil(source.bounds.w * scale)), ph = LONG(std::ceil(source.bounds.h * scale));
        if (pw <= 0 || ph <= 0) return false;

        std::string bytes;
        tgw_document_layer_content(m_document, source.id, Sink(bytes));
        twlite::DisplayList content;
        if (!twlite::wire::decode(bytes, {}, content)) return false;

        // As for the document's surface: a new size is a new surface, swapped in once drawn.
        CompositionDrawingSurface target = layer.surface;
        if (!target || pw != layer.surfaceWidth || ph != layer.surfaceHeight)
        {
            target = GraphicsDevice::Current().CompositionDevice(m_root.Compositor()).CreateDrawingSurface({ float(pw), float(ph) },
                winrt::GraphicsDirectX::DirectXPixelFormat::B8G8R8A8UIntNormalized, winrt::GraphicsDirectX::DirectXAlphaMode::Premultiplied);
        }
        auto interop = target.as<winrt::UICompositionInterop::ICompositionDrawingSurfaceInterop>();

        winrt::com_ptr<ID2D1DeviceContext> ctx;
        POINT offset;
        winrt::check_hresult(interop->BeginDraw(nullptr, __uuidof(ID2D1DeviceContext), ctx.put_void(), &offset));
        ctx->Clear(D2D1::ColorF(0, 0));
        ctx->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
        ctx->SetTransform(D2D1::Matrix3x2F::Translation(-source.bounds.x, -source.bounds.y) * D2D1::Matrix3x2F::Scale(scale, scale) *
                          D2D1::Matrix3x2F::Translation(float(offset.x), float(offset.y)));
        m_backend.paint(content, ctx.get());
        winrt::check_hresult(interop->EndDraw());

        if (target != layer.surface)
        {
            if (!layer.brush)
            {
                layer.brush = m_root.Compositor().CreateSurfaceBrush();
                layer.brush.Stretch(CompositionStretch::Fill);
                layer.visual.Brush(layer.brush);
            }
            layer.brush.Surface(target);
            layer.surface = target;
            layer.surfaceWidth = pw;
            layer.surfaceHeight = ph;
        }
        layer.visual.Size({ source.bounds.w, source.bounds.h });
        layer.bounds = source.bounds;
        layer.rasterScale = source.raster_scale;
        layer.contentVersion = source.content_version;
        return true;
    }

    void SurfaceRenderer::startTrack(LayerVisual& layer, const twlite::Layer& source)
    {
        auto compositor = m_root.Compositor();
        double duration = 0;
        auto keys = twlite::resume_track(source.track, tgw_clock() - source.track.start, duration);
        if (keys.empty()) return;

        // The content is drawn from the bounds' top left: the key's matrix takes document
        // coordinates, the visual's own start at the bounds.
        auto local = [&](const twlite::LayerKey& k) { return k.matrix * twlite::Affine::translate(source.bounds.x, source.bounds.y); };
        layer.props.StopAnimation(L"M");
        layer.props.StopAnimation(L"T");
        layer.visual.StopAnimation(L"Opacity");
        if (keys.size() == 1 || duration <= 0)
        {
            twlite::Affine m = local(keys.back());
            layer.props.InsertVector4(L"M", { m.a, m.b, m.c, m.d });
            layer.props.InsertVector2(L"T", { m.e, m.f });
            layer.visual.Opacity(keys.back().opacity);
        }
        else
        {
            auto linear = compositor.CreateLinearEasingFunction();
            auto m = compositor.CreateVector4KeyFrameAnimation();
            auto t = compositor.CreateVector2KeyFrameAnimation();
            auto o = compositor.CreateScalarKeyFrameAnimation();
            for (const twlite::LayerKey& k : keys)
            {
                twlite::Affine a = local(k);
                m.InsertKeyFrame(k.t, { a.a, a.b, a.c, a.d }, linear);
                t.InsertKeyFrame(k.t, { a.e, a.f }, linear);
                o.InsertKeyFrame(k.t, k.opacity, linear);
            }
            auto span = std::chrono::duration_cast<winrt::Windows::Foundation::TimeSpan>(std::chrono::duration<double>(std::max(duration, 0.001)));
            for (KeyFrameAnimation animation : { KeyFrameAnimation(m), KeyFrameAnimation(t), KeyFrameAnimation(o) })
            {
                animation.Duration(span);
                animation.IterationBehavior(source.track.repeat ? AnimationIterationBehavior::Forever : AnimationIterationBehavior::Count);
                animation.IterationCount(1);
                animation.StopBehavior(AnimationStopBehavior::LeaveCurrentValue);
            }
            // Started in the same commit, the three share a start time and stay in step.
            layer.props.StartAnimation(L"M", m);
            layer.props.StartAnimation(L"T", t);
            layer.visual.StartAnimation(L"Opacity", o);
        }
        layer.trackVersion = source.track_version;
    }

    void SurfaceRenderer::requestFrame()
    {
        {
            std::lock_guard l(m_clockMutex);
            if (m_frozen || m_frameRequested) return;
            m_frameRequested = true;
        }
        m_clockCv.notify_all();
    }

    void SurfaceRenderer::schedulePaint()
    {
        {
            std::lock_guard l(m_clockMutex);
            if (m_paintScheduled || m_stopClock) return;
            m_paintScheduled = true;
        }
        m_clockCv.notify_all();
    }

    void SurfaceRenderer::clockLoop()
    {
        for (;;)
        {
            bool frame, paint, tick;
            {
                std::unique_lock l(m_clockMutex);
                auto ready = [&] { return m_stopClock || m_frameRequested || m_paintScheduled || (m_ticking && m_visible); };
                bool woken = false;
                while (!ready())
                {
                    if (m_wakeAt && m_visible)
                    {
                        auto at = *m_wakeAt;
                        if (!m_clockCv.wait_until(l, at, ready) && m_wakeAt == at)
                        {
                            woken = true;
                            m_wakeAt.reset();
                            break;
                        }
                    }
                    else
                    {
                        m_clockCv.wait(l);
                    }
                }
                if (m_stopClock) return;

                // One tick: like rAF before the browser's paint, the callback first, the raster after.
                l.unlock();
                waitForTick();
                l.lock();
                if (m_stopClock) return;

                frame = m_frameRequested;
                paint = m_paintScheduled;
                tick = (m_ticking && m_visible) || woken;
                m_frameRequested = false;
                m_paintScheduled = false;
            }

            if (frame) dispatch({ { {}, std::format("{{\"type\":\"frame\",\"time\":{}}}", nowMs()) } });
            if (tick)
            {
                // Animations advance and coalesced moves go out once per frame, before the paint.
                auto state = call([&](const TgwOutput& output, TgwState& after) { tgw_document_tick(m_document, &output, &after); });
                if (!state) return;
                {
                    std::lock_guard l(m_clockMutex);
                    m_ticking = state->ticking;
                }
                paint = paint || state->dirty;
            }
            if (paint) this->paint();
        }
    }

    // On the compositor's frames, so that ticks keep in step with the display: the first frame within half a
    // refresh of the interval. A timed wait rounds up to the system timer's 15.6 ms, so 1/60 s took two.
    void SurfaceRenderer::waitForTick()
    {
        using namespace std::chrono;
        const auto interval = duration_cast<steady_clock::duration>(duration<double>(kTickSeconds));
        HANDLE stop = m_stopEvent.get();

        steady_clock::time_point previous;
        for (;;)
        {
            DWORD result = GraphicsDevice::WaitForCompositorClock(stop, kClockTimeoutMs);
            if (result == WAIT_FAILED) break;
            if (result == WAIT_OBJECT_0) return;

            auto now = steady_clock::now();
            if (result == WAIT_OBJECT_0 + 1)
            {
                if (previous != steady_clock::time_point()) m_refresh = now - previous;
                previous = now;
            }

            if (now - m_lastTick + m_refresh / 2 >= interval)
            {
                m_lastTick = now;
                return;
            }
        }

        if (!m_timer) m_timer.attach(CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS));

        auto remaining = m_lastTick + interval - steady_clock::now();
        if (remaining > steady_clock::duration::zero())
        {
            LARGE_INTEGER due;
            due.QuadPart = -duration_cast<duration<LONGLONG, std::ratio<1, 10'000'000>>>(remaining).count();
            HANDLE handles[] = { stop, m_timer.get() };
            if (m_timer && SetWaitableTimer(m_timer.get(), &due, 0, nullptr, nullptr, FALSE))
            {
                WaitForMultipleObjects(2, handles, FALSE, INFINITE);
            }
            else
            {
                WaitForSingleObject(stop, DWORD(duration_cast<milliseconds>(remaining).count()) + 1);
            }
        }

        m_lastTick = steady_clock::now();
    }
}
