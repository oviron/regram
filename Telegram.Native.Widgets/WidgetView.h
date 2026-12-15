#pragma once

#include "WidgetView.g.h"

#include "SurfaceRenderer.h"
#include "WidgetTypes.h"
#include "telegram_widgets.h"
#include "twidget/icu_intl.h"

#include <map>
#include <string_view>

namespace winrt::Telegram::Native::Widgets::implementation
{
    struct WidgetView : WidgetViewT<WidgetView>
    {
        WidgetView(UIComposition::Compositor const& compositor, array_view<uint8_t const> html, Telegram::Native::Widgets::WidgetTheme const& theme, Telegram::Native::Widgets::WidgetOptions const& options);
        ~WidgetView();

        static void LoadResources(hstring const& directory);

        UIComposition::Visual Visual() const { return m_visual; }
        double ContentHeight() const { return m_height; }
        bool KeepsBottom() const { return m_keepsBottom; }
        bool IsLoaded() const { return m_loaded; }
        bool IsDead() const { return m_dead; }
        hstring Error();
        hstring Summary();
        bool WatchesPublicData() const { return m_watchesPublicData; }

        void Start();
        void SetTheme(Telegram::Native::Widgets::WidgetTheme const& theme);
        void SetWidth(double width);
        void SetVisible(bool visible);
        void SetData(hstring const& chatData, hstring const& publicData);
        void SetContentSafeArea(Telegram::Native::Widgets::WidgetContentSafeArea const& area);
        int32_t Pointer(int32_t action, double x, double y, int32_t pointerId, bool primary, bool mouse, int32_t modifiers, int32_t button);
        void Hover(int32_t action, double x, double y, int32_t modifiers);
        hstring SelectedText();
        bool ClearSelection();
        void Close();

        event_token Changed(Windows::Foundation::TypedEventHandler<Telegram::Native::Widgets::WidgetView, Windows::Foundation::IInspectable> const& handler);
        void Changed(event_token const& token) noexcept;
        event_token ActionRequested(Windows::Foundation::TypedEventHandler<Telegram::Native::Widgets::WidgetView, Telegram::Native::Widgets::WidgetAction> const& handler);
        void ActionRequested(event_token const& token) noexcept;
        event_token StorageCommitted(Windows::Foundation::TypedEventHandler<Telegram::Native::Widgets::WidgetView, Telegram::Native::Widgets::WidgetStorageCommit> const& handler);
        void StorageCommitted(event_token const& token) noexcept;
        event_token RequestReceived(Windows::Foundation::TypedEventHandler<Telegram::Native::Widgets::WidgetView, Telegram::Native::Widgets::WidgetRequest> const& handler);
        void RequestReceived(event_token const& token) noexcept;
        event_token WalletRequested(Windows::Foundation::TypedEventHandler<Telegram::Native::Widgets::WidgetView, Telegram::Native::Widgets::WidgetWalletCall> const& handler);
        void WalletRequested(event_token const& token) noexcept;
        event_token CopyTextRequested(Windows::Foundation::TypedEventHandler<Telegram::Native::Widgets::WidgetView, hstring> const& handler);
        void CopyTextRequested(event_token const& token) noexcept;

    private:
        // The engine's widget, for the answers of requests, which can outlive the view.
        struct Handle
        {
            std::mutex lock;
            TgwWidget* widget = nullptr;
        };

        // On m_creator: building a widget loads the validator's runtime and bundle and starts its threads,
        // about 10 ms that would otherwise land on the caller's thread, which is the UI thread.
        void Create();
        // The engine's callbacks (TgwHost).
        TgwHost Host();
        void* CreateRenderer(bool dark, double width);
        void OnLog(std::string_view level, std::string_view text);
        void OnDiag(std::string_view kind, std::string_view detail);
        void OnStats(const TgwStats& stats);
        void OnDied(std::string_view reason);
        void OnRendered();
        void OnAction(int32_t kind, TgwBytes url, TgwBytes hapticKind, TgwBytes hapticValue);
        void OnStorage(TgwBytes area, const TgwPair* values, size_t count);
        bool OnRequest(int64_t id, TgwBytes data, bool wallet);
        bool OnWallet(int64_t id, bool signData, TgwBytes json, TgwBytes data);
        WidgetResponder::Respond Responder(int64_t id) const;
        double Elapsed() const;

        UIComposition::SpriteVisual m_visual{ nullptr };
        // The thread that made the view, where frames of a new height go up.
        UIDispatching::DispatcherQueue m_ui{ nullptr };
        double m_dpr;
        UIComposition::CompositionSurfaceBrush m_brush{ nullptr };
        std::unique_ptr<twidget::IcuIntl> m_intl;
        std::thread m_creator;

        // Every call into m_widget and m_renderer holds it, so Close cannot destroy them in the middle of one.
        std::mutex m_lock;
        TgwWidget* m_widget = nullptr;
        // The engine's, built and released by its callbacks.
        ::Widgets::SurfaceRenderer* m_renderer = nullptr;
        std::shared_ptr<Handle> m_handle = std::make_shared<Handle>();
        bool m_closing = false;
        bool m_visible = true;

        std::atomic<double> m_height{ 0 };
        std::atomic<bool> m_keepsBottom{ false };
        std::atomic<bool> m_loaded{ false };
        std::atomic<bool> m_dead{ false };
        std::atomic<bool> m_watchesPublicData{ false };

        // What the engine reported.
        struct Diagnostics
        {
            std::string error;
            int tasksAtError = 0;
            int errors = 0;
            double loadedMs = 0;
            double renderedMs = 0;
            TgwStats stats{};
            // Each kind's count and first detail.
            std::map<std::string, std::pair<int, std::string>, std::less<>> diags;
        };
        std::mutex m_diagnosticsLock;
        Diagnostics m_diagnostics;
        std::chrono::steady_clock::time_point m_createdAt = std::chrono::steady_clock::now();

        event<Windows::Foundation::TypedEventHandler<Telegram::Native::Widgets::WidgetView, Windows::Foundation::IInspectable>> m_changed;
        event<Windows::Foundation::TypedEventHandler<Telegram::Native::Widgets::WidgetView, Telegram::Native::Widgets::WidgetAction>> m_actionRequested;
        event<Windows::Foundation::TypedEventHandler<Telegram::Native::Widgets::WidgetView, Telegram::Native::Widgets::WidgetStorageCommit>> m_storageCommitted;
        event<Windows::Foundation::TypedEventHandler<Telegram::Native::Widgets::WidgetView, Telegram::Native::Widgets::WidgetRequest>> m_requestReceived;
        event<Windows::Foundation::TypedEventHandler<Telegram::Native::Widgets::WidgetView, Telegram::Native::Widgets::WidgetWalletCall>> m_walletRequested;
        event<Windows::Foundation::TypedEventHandler<Telegram::Native::Widgets::WidgetView, hstring>> m_copyTextRequested;
    };
}

namespace winrt::Telegram::Native::Widgets::factory_implementation
{
    struct WidgetView : WidgetViewT<WidgetView, implementation::WidgetView>
    {
    };
}
