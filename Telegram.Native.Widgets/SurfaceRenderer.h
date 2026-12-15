// The widget's document, laid out by the engine (telegram_widgets.h) and painted by Direct2D straight
// onto a CompositionDrawingSurface.
//
// Threading: the document takes one call at a time, so every one goes through one mutex here. The
// widget's thread (messages), the clock thread (frames and paints) and the UI thread (pointers) take
// turns. What the document says back is dispatched outside the lock.
#pragma once

#include "pch.h"

#include "compositor.h"
#include "d2d_backend.h"
#include "telegram_widgets.h"

#include <map>
#include <optional>
#include <string_view>

namespace Widgets
{
    class SurfaceRenderer final
    {
    public:
        // `root` shows `brush`, which holds a drawing surface; the document's compositor layers become its children. Null: the
        // document paints every frame into the surface instead.
        SurfaceRenderer(bool dark, double width, double dpr, winrt::UIComposition::CompositionSurfaceBrush brush,
            winrt::UIComposition::ContainerVisual root);
        ~SurfaceRenderer();

        // The engine's calls (TgwRenderer), on the widget's thread.
        void connect(TgwLink* link);
        void load();
        void send(std::string_view json);
        void setTheme(bool dark);
        void setWidth(double width);
        void destroy();

        // Input in CSS px, any thread. touch action: 0 down, 1 move, 2 up, 3 cancel; hover action: 0 move, 1 leave.
        // A primary press returns its gesture claim, bit0 horizontal drags, bit1 vertical, bit2 holds; anything else -1.
        int touch(int action, double x, double y, int pointer, bool primary, bool mouse, int modifiers, int button);
        void hover(int action, double x, double y, int modifiers);
        // The text a mouse drag selected ("" without one), and dropping it; any thread.
        std::string selectedText();
        bool clearSelection();
        // Off screen nothing animates: the clock stops ticking until the widget is back.
        void setVisible(bool visible);

        // A frame of a new height is installed on the UI thread, where the host resizes the bubble, so
        // that the two land in the same frame. Runs `install` there and returns true, or false when there
        // is no UI thread to post to. Set before load().
        std::function<bool(std::function<void()> install)> postToUi;
        // A frame of a new height is on screen: its CSS height, and whether its resize keeps the bottom
        // still. On the UI thread, or on the clock thread when the UI thread did not get to it in time.
        std::function<void(double height, bool keepsBottom)> onPresented;
        // The widget's resize anchor, which the frames of the heights that follow carry; any thread.
        void setKeepsBottom(bool keepsBottom) { m_keepsBottom = keepsBottom; }
        // The ops the widget loaded with are applied (TgwHost::rendered); any thread, the first call counts.
        // onSettled runs once the frame drawn after them is up: until then the frame on screen is the empty page's, whose
        // height is not the widget's. On the clock thread, after that frame's onPresented.
        void settle();
        std::function<void()> onSettled;

        int paints() const { return m_paints; }
        double lastPaintMs() const { return m_lastPaintMs; }
        double lastBuildMs() const { return m_lastBuildMs; }
        int builds() const { return m_builds; }
        int patchedBuilds() const { return m_patched; }
        int layers() const { return m_layerCount; }

    private:
        // One compositor layer of the document (compositor.h): a sprite showing the layer's content,
        // under a container that clips it when an ancestor clips. Its transform is an expression
        // over `props`, whose M (a, b, c, d) and T (e, f) keyframes interpolate linearly, component
        // by component, as the document baked them.
        struct LayerVisual
        {
            uint64_t contentVersion = 0;
            uint64_t trackVersion = 0;
            twlite::Rect bounds;
            float rasterScale = 0;
            bool hasClip = false;
            twlite::Rect clip;
            twlite::Radii clipRadii;
            winrt::UIComposition::SpriteVisual visual{ nullptr };
            winrt::UIComposition::ContainerVisual clipVisual{ nullptr };
            winrt::UIComposition::CompositionDrawingSurface surface{ nullptr };
            winrt::UIComposition::CompositionSurfaceBrush brush{ nullptr };
            LONG surfaceWidth = 0;
            LONG surfaceHeight = 0;
            winrt::UIComposition::CompositionPropertySet props{ nullptr };
        };
        // Adds and updates layers; pruneLayers drops the ones `composition` no longer has.
        void applyComposition(const std::vector<twlite::Layer>& layers);
        void pruneLayers(const std::vector<twlite::Layer>& layers);
        bool drawLayer(LayerVisual& layer, const twlite::Layer& source);
        void startTrack(LayerVisual& layer, const twlite::Layer& source);
        void setWake(double seconds);

        // What the document said during a call: messages, and diagnostics with their kind.
        struct Output
        {
            std::string kind;
            std::string text;
        };
        void dispatch(const std::vector<Output>& output);
        // Runs `call` on the document under the lock and returns the state it left, or none once destroyed.
        template <class Call> std::optional<TgwState> call(Call&& call);
        // call(), then repaints and keeps ticking as the document asks.
        template <class Call> void run(Call&& call);
        void setTicking(bool ticking);
        void schedulePaint();
        void requestFrame();
        void clockLoop();
        // From the last tick to the next one, or until destroy().
        void waitForTick();
        void paint();
        void draw();
        // A frame drawn for a new height, waiting for the UI thread to show it.
        struct Presentation
        {
            winrt::UIComposition::CompositionDrawingSurface surface{ nullptr };
            winrt::com_ptr<winrt::UICompositionInterop::ICompositionDrawingSurfaceInterop> interop;
            uint32_t width = 0, height = 0;  // the surface's, physical px
            double cssHeight = 0;
            bool keepsBottom = false;
        };
        void present(Presentation frame);
        void install(const Presentation& frame);

        // The layers of the last paint, without their content.
        std::vector<twlite::Layer> layersOf() const;
        // The fonts, images and canvases the document asks for.
        static TgwBackend backend(twlite::D2DBackend* self);

        double m_dpr;
        twlite::D2DBackend m_backend;
        TgwDocument* m_document = nullptr;
        std::atomic<TgwLink*> m_link{ nullptr };
        winrt::UIComposition::CompositionSurfaceBrush m_brush;
        winrt::UIComposition::CompositionDrawingSurface m_surface;
        winrt::com_ptr<winrt::UICompositionInterop::ICompositionDrawingSurfaceInterop> m_interop;
        uint32_t m_surfaceWidth = 0;
        uint32_t m_surfaceHeight = 0;
        // The surface the brush showed before the last presentation: a new height is drawn into it, not
        // into the one on screen. The clock thread's, and the install's while the clock thread waits on it.
        winrt::UIComposition::CompositionDrawingSurface m_spare{ nullptr };
        uint32_t m_spareWidth = 0;
        uint32_t m_spareHeight = 0;
        double m_presentedHeight = -1;
        std::atomic<bool> m_keepsBottom{ false };
        std::mutex m_mutex; // every call into m_document, the surfaces and the layer visuals
        winrt::UIComposition::ContainerVisual m_root{ nullptr };
        std::map<int64_t, LayerVisual> m_layers;
        uint64_t m_compositionVersion = 0;
        std::atomic<int> m_layerCount{ 0 };

        // A tick every 1/60 s, on a display refresh like CADisplayLink / Choreographer in the demos.
        std::mutex m_clockMutex;
        std::condition_variable m_clockCv;
        std::thread m_clock;
        bool m_frameRequested = false;
        bool m_ticking = false; // the document animates or holds coalesced moves
        // Not ticking, the document still needs a tick here: an animation event, or a layer's track ending.
        std::optional<std::chrono::steady_clock::time_point> m_wakeAt;
        bool m_visible = true;
        bool m_paintScheduled = false;
        bool m_stopClock = false;
        // Set with m_stopClock: waitForTick waits on it, not on m_clockCv.
        winrt::handle m_stopEvent{ CreateEventW(nullptr, TRUE, FALSE, nullptr) };
        // The clock thread's.
        winrt::handle m_timer;
        std::chrono::steady_clock::time_point m_lastTick;
        std::chrono::steady_clock::duration m_refresh{};
        bool m_frozen = false;
        bool m_destroyed = false;
        // Under m_mutex.
        bool m_settleAsked = false;
        bool m_settling = false;

        std::atomic<int> m_paints{ 0 };
        std::atomic<double> m_lastPaintMs{ 0 };
        std::atomic<double> m_lastBuildMs{ 0 };
        std::atomic<int> m_builds{ 0 };
        std::atomic<int> m_patched{ 0 };
    };
}
