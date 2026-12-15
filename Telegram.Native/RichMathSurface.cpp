#include "pch.h"
#include "RichMathSurface.h"
#if __has_include("RichMathSurface.g.cpp")
#include "RichMathSurface.g.cpp"
#endif

#include <numbers>

namespace winrt::Telegram::Native::implementation
{
    namespace
    {
        // Draws into a target that may be drawing something else - a text layout with the
        // formula in one of its lines - so it composes onto the transform it finds, makes its
        // resources from the target's own factory, as a stroke style cannot cross to another,
        // and puts the target back as it was.
        class Painter
        {
        public:
            Painter(ID2D1RenderTarget* target, float x, float y)
                : m_target(target)
            {
                winrt::check_hresult(target->CreateSolidColorBrush(D2D1::ColorF(D2D1::ColorF::Black), m_brush.put()));

                target->GetTransform(&m_restore);
                m_antialias = target->GetAntialiasMode();
                m_textAntialias = target->GetTextAntialiasMode();

                target->SetAntialiasMode(D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
                target->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);

                // A translation rather than a position handed to the formula, which takes whole
                // pixels: in a line of text it rarely is one.
                m_base = D2D1::Matrix3x2F::Translation(x, y) * m_restore;
                ResetTransform();
            }

            ~Painter()
            {
                m_target->SetTransform(m_restore);
                m_target->SetAntialiasMode(m_antialias);
                m_target->SetTextAntialiasMode(m_textAntialias);
            }

            Painter(const Painter&) = delete;
            Painter& operator=(const Painter&) = delete;

            void Color(uint32_t argb)
            {
                m_brush->SetColor(D2D1::ColorF(argb & 0xffffff, (argb >> 24) / 255.f));
            }

            void Stroke(float width, float miterLimit, int32_t cap, int32_t join)
            {
                m_strokeWidth = width;

                if (m_miterLimit != miterLimit || m_cap != cap || m_join != join)
                {
                    m_miterLimit = miterLimit;
                    m_cap = cap;
                    m_join = join;
                    m_strokeStyle = nullptr;
                }
            }

            void StrokeWidth(float width)
            {
                m_strokeWidth = width;
            }

            void Font(const RichMathFont* font)
            {
                m_font = font;
            }

            void Translate(float x, float y)
            {
                Transform(D2D1::Matrix3x2F::Translation(x, y) * m_transform);
            }

            void Scale(float x, float y)
            {
                Transform(D2D1::Matrix3x2F::Scale(x, y) * m_transform);
            }

            void Rotate(float angle, float x, float y)
            {
                Transform(D2D1::Matrix3x2F::Rotation(angle / std::numbers::pi_v<float> * 180.f, D2D1::Point2F(x, y)) * m_transform);
            }

            void ResetTransform()
            {
                Transform(D2D1::Matrix3x2F::Identity());
            }

            void Text(const RichMathFont* font, const uint16_t* text, size_t length, float x, float y)
            {
                if (font == nullptr || !*font)
                {
                    return;
                }

                const auto layout = font->CreateLayout(reinterpret_cast<const wchar_t*>(text), length);
                m_target->DrawTextLayout(D2D1::Point2F(x, y - font->Ascent), layout.get(), m_brush.get());
            }

            void Text(const uint16_t* text, size_t length, float x, float y)
            {
                Text(m_font, text, length, x, y);
            }

            void DrawLine(float x1, float y1, float x2, float y2)
            {
                m_target->DrawLine(D2D1::Point2F(x1, y1), D2D1::Point2F(x2, y2), m_brush.get(), m_strokeWidth, StrokeStyle());
            }

            void DrawRectangle(float x, float y, float width, float height)
            {
                m_target->DrawRectangle(D2D1::RectF(x, y, x + width, y + height), m_brush.get(), m_strokeWidth, StrokeStyle());
            }

            void FillRectangle(float x, float y, float width, float height)
            {
                m_target->FillRectangle(D2D1::RectF(x, y, x + width, y + height), m_brush.get());
            }

            void DrawRoundedRectangle(float x, float y, float width, float height, float radiusX, float radiusY)
            {
                m_target->DrawRoundedRectangle(D2D1::RoundedRect(D2D1::RectF(x, y, x + width, y + height), radiusX, radiusY), m_brush.get(), m_strokeWidth, StrokeStyle());
            }

            void FillRoundedRectangle(float x, float y, float width, float height, float radiusX, float radiusY)
            {
                m_target->FillRoundedRectangle(D2D1::RoundedRect(D2D1::RectF(x, y, x + width, y + height), radiusX, radiusY), m_brush.get());
            }

        private:
            static constexpr int32_t CapRound = 1;
            static constexpr int32_t CapSquare = 2;
            static constexpr int32_t JoinBevel = 0;
            static constexpr int32_t JoinRound = 2;

            void Transform(const D2D1::Matrix3x2F& transform)
            {
                m_transform = transform;
                m_target->SetTransform(m_transform * m_base);
            }

            ID2D1StrokeStyle* StrokeStyle()
            {
                if (m_strokeStyle == nullptr)
                {
                    const auto cap = m_cap == CapRound
                        ? D2D1_CAP_STYLE_ROUND
                        : m_cap == CapSquare
                        ? D2D1_CAP_STYLE_SQUARE
                        : D2D1_CAP_STYLE_FLAT;
                    const auto join = m_join == JoinRound
                        ? D2D1_LINE_JOIN_ROUND
                        : m_join == JoinBevel
                        ? D2D1_LINE_JOIN_BEVEL
                        : D2D1_LINE_JOIN_MITER;

                    winrt::com_ptr<ID2D1Factory> factory;
                    m_target->GetFactory(factory.put());

                    winrt::check_hresult(factory->CreateStrokeStyle(D2D1::StrokeStyleProperties(cap, cap, D2D1_CAP_STYLE_ROUND, join, (std::max)(m_miterLimit, 1.f)), nullptr, 0, m_strokeStyle.put()));
                }

                return m_strokeStyle.get();
            }

            ID2D1RenderTarget* m_target;

            winrt::com_ptr<ID2D1SolidColorBrush> m_brush;
            winrt::com_ptr<ID2D1StrokeStyle> m_strokeStyle;

            const RichMathFont* m_font{ nullptr };

            float m_strokeWidth{ 1 };
            float m_miterLimit{ 0 };
            int32_t m_cap{ CapRound };
            int32_t m_join{ JoinRound };

            D2D1::Matrix3x2F m_transform;
            D2D1::Matrix3x2F m_base;
            D2D1::Matrix3x2F m_restore;
            D2D1_ANTIALIAS_MODE m_antialias;
            D2D1_TEXT_ANTIALIAS_MODE m_textAntialias;
        };
    }

    RichMathSurface::RichMathSurface(hstring formula)
    {
        // Laid out at LayoutWidth whatever the caller has room for: a formula wider than that
        // scrolls, it does not reflow.
        m_formula.reset(tmath_layout(reinterpret_cast<const uint16_t*>(formula.data()), formula.size(), LayoutWidth, TextSize, LineSpace, Foreground, &RichMathSurface::Measure, this));

        winrt::check_hresult(m_measureResult);

        // How the caller learns this was not a formula: the projection turns it into the
        // exception it catches.
        if (tmath_status(m_formula.get()) != TMATH_OK)
        {
            throw winrt::hresult_invalid_argument(winrt::to_hstring(reinterpret_cast<const char*>(tmath_error(m_formula.get(), nullptr))));
        }

        m_pixelWidth = tmath_width(m_formula.get());
        m_pixelHeight = tmath_height(m_formula.get());
        m_baseline = tmath_baseline(m_formula.get());
    }

    TMathRect RichMathSurface::Measure(void* context, const uint8_t* family, size_t familyLength, int32_t style, int32_t size, const uint16_t* text, size_t textLength) noexcept
    {
        auto self = static_cast<RichMathSurface*>(context);

        try
        {
            const std::string_view name(reinterpret_cast<const char*>(family), familyLength);
            auto font = self->FindTextFont(name, style, size);

            if (font == nullptr)
            {
                std::string owned(name);
                auto created = RichMathFont::Text(owned, style, size);
                font = &self->m_textFonts.emplace_back(std::move(owned), style, size, std::move(created)).Font;
            }

            DWRITE_TEXT_METRICS metrics;
            winrt::check_hresult(font->CreateLayout(reinterpret_cast<const wchar_t*>(text), textLength)->GetMetrics(&metrics));

            return { 0, -font->Ascent, metrics.widthIncludingTrailingWhitespace, metrics.height };
        }
        catch (...)
        {
            self->m_measureResult = winrt::to_hresult();
            return {};
        }
    }

    const RichMathFont* RichMathSurface::FindTextFont(std::string_view family, int32_t style, int32_t size) const
    {
        for (const auto& font : m_textFonts)
        {
            if (font.Style == style && font.Size == size && font.Family == family)
            {
                return &font.Font;
            }
        }

        return nullptr;
    }

    void RichMathSurface::Close()
    {
        m_formula.reset();
        m_textFonts.clear();
    }

    int32_t RichMathSurface::PixelWidth()
    {
        return m_pixelWidth;
    }

    int32_t RichMathSurface::PixelHeight()
    {
        return m_pixelHeight;
    }

    float RichMathSurface::Baseline()
    {
        return m_baseline;
    }

    void RichMathSurface::Draw(ID2D1RenderTarget* target, float x, float y, winrt::Windows::UI::Color foreground)
    {
        if (m_formula == nullptr || target == nullptr)
        {
            return;
        }

        const uint32_t color = ((uint32_t)foreground.A << 24) | ((uint32_t)foreground.R << 16) | ((uint32_t)foreground.G << 8) | foreground.B;

        Painter painter(target, x, y);
        TMathOp op;

        for (size_t i = 0; tmath_op(m_formula.get(), i, &op); i++)
        {
            const auto v = op.values;

            switch (op.kind)
            {
            case TMATH_OP_SET_COLOR:
                painter.Color(op.color == Foreground ? color : op.color);
                break;
            case TMATH_OP_SET_STROKE:
                painter.Stroke(v[0], v[1], op.ints[0], op.ints[1]);
                break;
            case TMATH_OP_SET_STROKE_WIDTH:
                painter.StrokeWidth(v[0]);
                break;
            case TMATH_OP_SET_FONT:
                painter.Font(&RichMathFont::Glyphs(op.ints[0]));
                break;
            case TMATH_OP_TRANSLATE:
                painter.Translate(v[0], v[1]);
                break;
            case TMATH_OP_SCALE:
                painter.Scale(v[0], v[1]);
                break;
            case TMATH_OP_ROTATE:
                painter.Rotate(v[0], 0, 0);
                break;
            case TMATH_OP_ROTATE_AT:
                painter.Rotate(v[0], v[1], v[2]);
                break;
            case TMATH_OP_RESET:
                painter.ResetTransform();
                break;
            case TMATH_OP_DRAW_CHAR:
            {
                const auto unit = (uint16_t)op.ints[0];
                painter.Text(&unit, 1, v[0], v[1]);
                break;
            }
            case TMATH_OP_DRAW_TEXT:
                painter.Text(op.text, op.text_len, v[0], v[1]);
                break;
            case TMATH_OP_DRAW_LINE:
                painter.DrawLine(v[0], v[1], v[2], v[3]);
                break;
            case TMATH_OP_DRAW_RECT:
                painter.DrawRectangle(v[0], v[1], v[2], v[3]);
                break;
            case TMATH_OP_FILL_RECT:
                painter.FillRectangle(v[0], v[1], v[2], v[3]);
                break;
            case TMATH_OP_DRAW_ROUND_RECT:
                painter.DrawRoundedRectangle(v[0], v[1], v[2], v[3], v[4], v[5]);
                break;
            case TMATH_OP_FILL_ROUND_RECT:
                painter.FillRoundedRectangle(v[0], v[1], v[2], v[3], v[4], v[5]);
                break;
            case TMATH_OP_LAYOUT:
                painter.Text(FindTextFont(std::string_view(reinterpret_cast<const char*>(op.family), op.family_len), op.style, op.pixel_size), op.text, op.text_len, v[0], v[1]);
                break;
            }
        }
    }
}
