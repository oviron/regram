#include "pch.h"
#include "StartupSplash.h"
#if __has_include("StartupSplash.g.cpp")
#include "StartupSplash.g.cpp"
#endif

// Before NativeUtils.h: its global using-directives make the ABI headers' FontWeight typedef bind to
// the projected type, which then clashes with the ABI struct.
#include <DispatcherQueue.h>
#include <dwmapi.h>
#include <functional>
#include <shellscalingapi.h>
#include <windows.graphics.interop.h>
#include <windows.ui.composition.interop.h>

#include "NativeUtils.h"

#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Foundation.Metadata.h>
#include <winrt/Windows.Foundation.Numerics.h>
#include <winrt/Windows.Graphics.h>
#include <winrt/Windows.System.h>
#include <winrt/Windows.UI.Composition.h>
#include <winrt/Windows.UI.Composition.Desktop.h>

#pragma comment(lib, "CoreMessaging.lib")
#pragma comment(lib, "dwmapi.lib")
#pragma comment(lib, "shcore.lib")

using namespace std::chrono_literals;
using namespace winrt::Windows::Foundation::Numerics;

namespace winrt::Telegram::Native::implementation
{
    namespace
    {
        // The system compositor, not UIComposition: the app's compositor commits from the UI
        // thread, and the UI thread is what is busy with the first frame this splash covers.
        namespace Composition = winrt::Windows::UI::Composition;

        // The logo's 320 x 320 viewport at 192 DIP, which makes the circle 120 DIP across.
        constexpr float LogoScale = 0.6f;

        constexpr auto AnimationDelay = 200ms;
        constexpr auto AnimationDuration = 300ms;
        constexpr auto FadeInDuration = 100ms;
        constexpr auto FadeOutDuration = 150ms;

        // A splash that is not up by then only costs the frames the window would have shown anyway.
        constexpr DWORD CommitTimeout = 250;

        // The plane at its final position. Its animated path only differs from this by a
        // (-120, 120) translation, so it is animated as an offset.
        constexpr const char* PlanePath =
            "M 105.266 158.944 C 134.418 146.243 153.857 137.87 163.583 133.824 C 191.355 122.273 197.125 120.267 200.886 120.199 "
            "C 201.714 120.186 203.563 120.391 204.761 121.363 C 205.773 122.184 206.051 123.293 206.185 124.071 "
            "C 206.318 124.85 206.484 126.623 206.352 128.008 C 204.847 143.82 198.335 182.193 195.022 199.903 "
            "C 193.62 207.397 190.86 209.91 188.188 210.155 C 182.381 210.69 177.971 206.318 172.347 202.631 "
            "C 163.545 196.861 158.573 193.27 150.03 187.64 C 140.157 181.134 146.557 177.558 152.184 171.714 "
            "C 153.656 170.184 179.243 146.911 179.738 144.8 C 179.8 144.536 179.858 143.552 179.273 143.032 "
            "C 178.688 142.512 177.825 142.69 177.202 142.831 C 176.32 143.032 162.26 152.325 135.022 170.711 "
            "C 131.031 173.452 127.416 174.787 124.177 174.717 C 120.607 174.64 113.739 172.698 108.633 171.038 "
            "C 102.37 169.003 97.393 167.927 97.826 164.469 C 98.052 162.669 100.532 160.827 105.266 158.944 Z";

        struct GeometrySource : implements<GeometrySource, winrt::Windows::Graphics::IGeometrySource2D, ABI::Windows::Graphics::IGeometrySource2DInterop>
        {
            com_ptr<ID2D1Geometry> geometry;

            explicit GeometrySource(com_ptr<ID2D1Geometry> value)
                : geometry(std::move(value))
            {
            }

            IFACEMETHODIMP GetGeometry(ID2D1Geometry** value) override
            {
                geometry.copy_to(value);
                return S_OK;
            }

            IFACEMETHODIMP TryGetGeometryUsingFactory(ID2D1Factory*, ID2D1Geometry** value) override
            {
                *value = nullptr;
                return E_NOTIMPL;
            }
        };

        // Only the commands the path above uses: M, C and Z.
        com_ptr<ID2D1Geometry> ParsePath(const char* data)
        {
            com_ptr<ID2D1Factory> factory;
            check_hresult(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, __uuidof(ID2D1Factory), factory.put_void()));

            com_ptr<ID2D1PathGeometry> path;
            check_hresult(factory->CreatePathGeometry(path.put()));

            com_ptr<ID2D1GeometrySink> sink;
            check_hresult(path->Open(sink.put()));

            auto p = data;
            auto number = [&]
            {
                char* end;
                auto value = strtof(p, &end);
                p = end;
                return value;
            };

            while (*p)
            {
                switch (*p++)
                {
                case 'M':
                {
                    auto x = number();
                    auto y = number();
                    sink->BeginFigure({ x, y }, D2D1_FIGURE_BEGIN_FILLED);
                    break;
                }
                case 'C':
                {
                    D2D1_BEZIER_SEGMENT segment;
                    segment.point1 = { number(), number() };
                    segment.point2 = { number(), number() };
                    segment.point3 = { number(), number() };
                    sink->AddBezier(segment);
                    break;
                }
                case 'Z':
                    sink->EndFigure(D2D1_FIGURE_END_CLOSED);
                    break;
                }
            }

            check_hresult(sink->Close());
            return path.as<ID2D1Geometry>();
        }

        // An overshoot curve with tension 2, which no cubic bezier matches, so it is sampled.
        float Overshoot(float t)
        {
            auto u = t - 1;
            return u * u * (3 * u + 2) + 1;
        }

        constexpr int OvershootSteps = 24;

        struct Splash
        {
            Windows::System::DispatcherQueueController queue{ nullptr };
            handle shown{ CreateEventW(nullptr, TRUE, FALSE, nullptr) };

            HWND hwnd = nullptr;

            // From here on, the splash thread's only.
            UINT dpi = 0;
            HWINEVENTHOOK showHook = nullptr;
            HWINEVENTHOOK moveHook = nullptr;

            Composition::Compositor compositor{ nullptr };
            Composition::Desktop::DesktopWindowTarget target{ nullptr };
            Composition::ContainerVisual root{ nullptr };
            Composition::ContainerVisual logo{ nullptr };
            std::function<void()> animate;

            // Whichever of the two comes second deletes the splash: the commit can complete after
            // the splash was already hidden, and then still reaches it.
            bool committed = false;
            bool closed = false;
        };

        // The UI thread's only. Never released at process exit: a static holding composition objects
        // would release them from the DLL's atexit table, after the threads they wait on are gone.
        Splash* s_current = nullptr;

        // The splash thread's only: the window event callback has no context of its own.
        Splash* s_watched = nullptr;

        // The monitor's rather than the window's, which would only differ if the window had not
        // taken the scale of where it was placed yet.
        UINT GetMonitorDpi(HWND hwnd)
        {
            UINT dpi;
            UINT unused;
            if (SUCCEEDED(GetDpiForMonitor(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), MDT_EFFECTIVE_DPI, &dpi, &unused)))
            {
                return dpi;
            }

            return GetDpiForWindow(hwnd);
        }

        void UpdateScale(Splash* splash)
        {
            auto dpi = GetMonitorDpi(splash->hwnd);
            if (dpi == 0 || dpi == splash->dpi || splash->logo == nullptr)
            {
                return;
            }

            splash->dpi = dpi;

            auto scale = dpi / 96.0f * LogoScale;
            splash->logo.Scale({ scale, scale, 1 });
        }

        void CALLBACK OnWindowEvent(HWINEVENTHOOK, DWORD, HWND hwnd, LONG idObject, LONG, DWORD, DWORD)
        {
            if (s_watched && hwnd == s_watched->hwnd && idObject == OBJID_WINDOW)
            {
                UpdateScale(s_watched);
            }
        }

        // The window can still move to a monitor at another scale after this, its first show
        // included. AppWindow.Changed would say so on the UI thread, which is the thread busy for
        // as long as the splash is up, so the splash thread watches the window itself.
        void Watch(Splash* splash)
        {
            DWORD process;
            auto thread = GetWindowThreadProcessId(splash->hwnd, &process);

            s_watched = splash;
            splash->showHook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, nullptr, OnWindowEvent, process, thread, WINEVENT_OUTOFCONTEXT);
            splash->moveHook = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, nullptr, OnWindowEvent, process, thread, WINEVENT_OUTOFCONTEXT);
        }

        void Build(Splash* splash, Windows::UI::Color background)
        {
            auto hwnd = splash->hwnd;

            // Watched before the DPI is read, so that a move after the read still gets here.
            Watch(splash);
            splash->dpi = GetMonitorDpi(hwnd);

            auto scale = splash->dpi / 96.0f * LogoScale;
            auto c = splash->compositor = Composition::Compositor();

            // Topmost, so that it draws over the child window WinUI's content is hosted in.
            auto interop = c.as<ABI::Windows::UI::Composition::Desktop::ICompositorDesktopInterop>();
            check_hresult(interop->CreateDesktopWindowTarget(hwnd, TRUE,
                reinterpret_cast<ABI::Windows::UI::Composition::Desktop::IDesktopWindowTarget**>(put_abi(splash->target))));

            auto root = splash->root = c.CreateContainerVisual();
            root.RelativeSizeAdjustment({ 1, 1 });

            auto fill = c.CreateSpriteVisual();
            fill.RelativeSizeAdjustment({ 1, 1 });
            fill.Brush(c.CreateColorBrush(background));
            root.Children().InsertAtTop(fill);

            auto logo = splash->logo = c.CreateContainerVisual();
            logo.Size({ 320, 320 });
            // No CenterPoint: the anchor's offset is taken after the scale, so a centre point as
            // well moves the logo off centre by 160 * (1 - scale).
            logo.AnchorPoint({ 0.5f, 0.5f });
            logo.RelativeOffsetAdjustment({ 0.5f, 0.5f, 0 });
            logo.Scale({ scale, scale, 1 });
            root.Children().InsertAtTop(logo);

            auto linear = c.CreateLinearEasingFunction();

            auto appear = c.CreateScalarKeyFrameAnimation();
            appear.InsertKeyFrame(0, 0, linear);
            appear.InsertKeyFrame(1, 1, c.CreateCubicBezierEasingFunction({ 0.4f, 0 }, { 0.2f, 1 }));
            appear.Duration(FadeInDuration);
            appear.DelayTime(AnimationDelay);
            appear.DelayBehavior(Composition::AnimationDelayBehavior::SetInitialValueBeforeDelay);

            // The circle grows from radius 50 to 100. It is the full circle scaled, rather than
            // its radius animated, so that the gradient grows with it.
            auto circleVisual = c.CreateShapeVisual();
            circleVisual.Size({ 320, 320 });
            circleVisual.Opacity(0);

            auto circle = c.CreateEllipseGeometry();
            circle.Center({ 160, 160 });
            circle.Radius({ 100, 100 });

            // The store splash screen's gradient, which spans its r=51 circle at (310, 150), mapped
            // onto this r=100 circle at (160, 160).
            auto gradient = c.CreateLinearGradientBrush();
            gradient.MappingMode(Composition::CompositionMappingMode::Absolute);
            gradient.StartPoint({ 104.444f, 93.333f });
            gradient.EndPoint({ 248.889f, 226.667f });
            gradient.ColorStops().Append(c.CreateColorGradientStop(0, { 0xFF, 0x29, 0xC3, 0xFF }));
            gradient.ColorStops().Append(c.CreateColorGradientStop(1, { 0xFF, 0x20, 0x52, 0xCB }));

            auto circleShape = c.CreateSpriteShape(circle);
            circleShape.FillBrush(gradient);
            circleShape.CenterPoint({ 160, 160 });
            circleShape.Scale({ 0.5f, 0.5f });
            circleVisual.Shapes().Append(circleShape);
            logo.Children().InsertAtTop(circleVisual);

            auto grow = c.CreateVector2KeyFrameAnimation();
            for (int i = 0; i <= OvershootSteps; i++)
            {
                auto t = float(i) / OvershootSteps;
                auto value = 0.5f + 0.5f * Overshoot(t);
                grow.InsertKeyFrame(t, { value, value }, linear);
            }
            grow.Duration(AnimationDuration);
            grow.DelayTime(AnimationDelay);
            grow.DelayBehavior(Composition::AnimationDelayBehavior::SetInitialValueBeforeDelay);

            // The plane scales from half size with the same overshoot, clipped to the full circle
            // in its own coordinates, while it travels in from the bottom left.
            auto planeVisual = c.CreateShapeVisual();
            planeVisual.Size({ 320, 320 });
            planeVisual.CenterPoint({ 160, 160, 0 });
            planeVisual.Scale({ 0.5f, 0.5f, 1 });
            planeVisual.Opacity(0);

            auto mask = c.CreateEllipseGeometry();
            mask.Center({ 160, 160 });
            mask.Radius({ 100, 100 });
            planeVisual.Clip(c.CreateGeometricClip(mask));

            auto planeShape = c.CreateSpriteShape(c.CreatePathGeometry(Composition::CompositionPath(make<GeometrySource>(ParsePath(PlanePath)))));
            planeShape.FillBrush(c.CreateColorBrush({ 0xFF, 0xFF, 0xFF, 0xFF }));
            planeShape.Offset({ -120, 120 });
            planeVisual.Shapes().Append(planeShape);
            logo.Children().InsertAtTop(planeVisual);

            auto scaleUp = c.CreateVector3KeyFrameAnimation();
            for (int i = 0; i <= OvershootSteps; i++)
            {
                auto t = float(i) / OvershootSteps;
                auto value = 0.5f + 0.5f * Overshoot(t);
                scaleUp.InsertKeyFrame(t, { value, value, 1 }, linear);
            }
            scaleUp.Duration(AnimationDuration);
            scaleUp.DelayTime(AnimationDelay);
            scaleUp.DelayBehavior(Composition::AnimationDelayBehavior::SetInitialValueBeforeDelay);

            auto travel = c.CreateVector2KeyFrameAnimation();
            travel.InsertKeyFrame(0, { -120, 120 }, linear);
            travel.InsertKeyFrame(1, { 0, 0 }, c.CreateCubicBezierEasingFunction({ 0, 0 }, { 0.2f, 1 }));
            travel.Duration(AnimationDuration);
            travel.DelayTime(AnimationDelay);
            travel.DelayBehavior(Composition::AnimationDelayBehavior::SetInitialValueBeforeDelay);

            splash->target.Root(root);

            // Started once the window can show them, rather than while the window is still hidden.
            splash->animate = [=]
            {
                circleVisual.StartAnimation(L"Opacity", appear);
                circleShape.StartAnimation(L"Scale", grow);
                planeVisual.StartAnimation(L"Opacity", appear);
                planeVisual.StartAnimation(L"Scale", scaleUp);
                planeShape.StartAnimation(L"Offset", travel);
            };
        }

        void Close(Splash* splash)
        {
            if (splash->showHook)
            {
                UnhookWinEvent(splash->showHook);
                splash->showHook = nullptr;
            }

            if (splash->moveHook)
            {
                UnhookWinEvent(splash->moveHook);
                splash->moveHook = nullptr;
            }

            if (s_watched == splash)
            {
                s_watched = nullptr;
            }

            if (splash->compositor)
            {
                // Null when Build failed to create it.
                if (splash->target)
                {
                    splash->target.Root(nullptr);
                    splash->target = nullptr;
                }

                splash->root = nullptr;
                splash->logo = nullptr;
                splash->animate = nullptr;
                splash->compositor.Close();
                splash->compositor = nullptr;
            }

            splash->closed = true;

            if (splash->committed)
            {
                auto queue = std::move(splash->queue);
                delete splash;
                queue.ShutdownQueueAsync();
            }
        }

        void OnCommitted(Splash* splash)
        {
            splash->committed = true;

            if (splash->closed)
            {
                Close(splash);
                return;
            }

            if (splash->animate)
            {
                splash->animate();
                splash->animate = nullptr;
            }

            SetEvent(splash->shown.get());
        }

        void WaitForCommit(Splash* splash)
        {
            if (Windows::Foundation::Metadata::ApiInformation::IsMethodPresent(L"Windows.UI.Composition.Compositor", L"RequestCommitAsync"))
            {
                splash->compositor.RequestCommitAsync().Completed([splash](auto&&, auto&&)
                {
                    OnCommitted(splash);
                });
            }
            else
            {
                // Windows 10 has no way to ask. The compositor commits once this thread is idle,
                // which a low priority item waits for, and DwmFlush then waits for a frame.
                splash->queue.DispatcherQueue().TryEnqueue(Windows::System::DispatcherQueuePriority::Low, [splash]
                {
                    DwmFlush();
                    OnCommitted(splash);
                });
            }
        }
    }

    void StartupSplash::Show(int64_t window, Windows::UI::Color background)
    {
        if (s_current)
        {
            return;
        }

        auto splash = new Splash();
        splash->hwnd = reinterpret_cast<HWND>(window);

        try
        {
            DispatcherQueueOptions options{ sizeof(DispatcherQueueOptions), DQTYPE_THREAD_DEDICATED, DQTAT_COM_STA };
            check_hresult(CreateDispatcherQueueController(options,
                reinterpret_cast<ABI::Windows::System::IDispatcherQueueController**>(put_abi(splash->queue))));
        }
        catch (...)
        {
            LOGGER_ERROR(L"0x{:08X}", static_cast<uint32_t>(to_hresult()));
            delete splash;
            return;
        }

        s_current = splash;

        splash->queue.DispatcherQueue().TryEnqueue([splash, background]
        {
            try
            {
                Build(splash, background);
                WaitForCommit(splash);
            }
            catch (...)
            {
                LOGGER_ERROR(L"0x{:08X}", static_cast<uint32_t>(to_hresult()));

                // Nothing to wait for. Hide still comes, and closes what was built.
                splash->committed = true;
                SetEvent(splash->shown.get());
            }
        });
    }

    void StartupSplash::WaitUntilShown()
    {
        if (s_current && WaitForSingleObject(s_current->shown.get(), CommitTimeout) != WAIT_OBJECT_0)
        {
            LOGGER_WARNING(L"Not committed in {} ms", CommitTimeout);
        }
    }

    void StartupSplash::Hide()
    {
        auto splash = std::exchange(s_current, nullptr);
        if (splash == nullptr)
        {
            return;
        }

        splash->queue.DispatcherQueue().TryEnqueue([splash]
        {
            if (splash->root == nullptr)
            {
                Close(splash);
                return;
            }

            try
            {
                auto fade = splash->compositor.CreateScalarKeyFrameAnimation();
                fade.InsertKeyFrame(1, 0);
                fade.Duration(FadeOutDuration);

                auto batch = splash->compositor.CreateScopedBatch(Composition::CompositionBatchTypes::Animation);
                splash->root.StartAnimation(L"Opacity", fade);
                batch.End();
                batch.Completed([splash](auto&&, auto&&)
                {
                    Close(splash);
                });
            }
            catch (...)
            {
                LOGGER_ERROR(L"0x{:08X}", static_cast<uint32_t>(to_hresult()));
                Close(splash);
            }
        });
    }
}
