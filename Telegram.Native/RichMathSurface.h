#pragma once

#include "RichMathSurface.g.h"

#include "RichMathFont.h"

#include <tmath.h>

#include <memory>
#include <vector>

namespace winrt::Telegram::Native::implementation
{
    struct RichMathSurface : RichMathSurfaceT<RichMathSurface>
    {
        // Parses the expression, and throws when it is not one.
        RichMathSurface(hstring formula);

        // The size the expression laid out to, in DIPs, and where its baseline sits in it as a
        // fraction of the height. Known from the parse, so a caller can give the formula its
        // place in a line before anything is drawn.
        int32_t PixelWidth();
        int32_t PixelHeight();
        float Baseline();

        // Draws at x/y in the target's own coordinates, composed onto whatever transform it
        // is already drawing with, and leaves it as it was found. Not projected: this is how a
        // native renderer that has a context open - a text layout with a formula in a line -
        // draws one without a bitmap in between. The caller is inside its own BeginDraw.
        void Draw(ID2D1RenderTarget* target, float x, float y, winrt::Windows::UI::Color foreground);

        // A parsed formula is not small, and this is held by an element that outlives the formula
        // it shows, so it is released rather than waited for.
        void Close();

    private:
        // What the expression is laid out for, in DIPs: the width a line wraps at, and the
        // size of the glyphs. It is parsed once at this size and drawn scaled, so neither has
        // anything to do with the rasterization scale.
        static constexpr int LayoutWidth = 600;
        static constexpr float TextSize = 18;
        static constexpr float LineSpace = TextSize * 0.25f;

        // Stands for the colour the formula is drawn with: the one of the text around it is only
        // known then, and a formula carries its colours from the moment it is laid out.
        static constexpr uint32_t Foreground = 0xfe010203;

        struct TextFont
        {
            std::string Family;
            int32_t Style;
            int32_t Size;

            RichMathFont Font;
        };

        struct FormulaDeleter
        {
            void operator()(TMathFormula* formula) const
            {
                tmath_free(formula);
            }
        };

        static TMathRect Measure(void* context, const uint8_t* family, size_t familyLength, int32_t style, int32_t size, const uint16_t* text, size_t textLength) noexcept;

        const RichMathFont* FindTextFont(std::string_view family, int32_t style, int32_t size) const;

        std::unique_ptr<TMathFormula, FormulaDeleter> m_formula;

        // The ones the formula's words were measured with, and are drawn with.
        std::vector<TextFont> m_textFonts;
        winrt::hresult m_measureResult{ S_OK };

        // Read after Close, so they are the object's own rather than the formula's.
        int32_t m_pixelWidth{ 0 };
        int32_t m_pixelHeight{ 0 };
        float m_baseline{ 0 };
    };
}

namespace winrt::Telegram::Native::factory_implementation
{
    struct RichMathSurface : RichMathSurfaceT<RichMathSurface, implementation::RichMathSurface>
    {
    };
}
