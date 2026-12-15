#pragma once

#include <cstdint>
#include <string>

#include <dwrite.h>
#include <winrt/base.h>

namespace winrt::Telegram::Native
{
    // A font a formula is set in. Immutable, and so is all of DirectWrite's shared factory, so
    // one is used from any thread.
    struct RichMathFont
    {
        winrt::com_ptr<IDWriteTextFormat> Format;

        // In DIPs, from the baseline up.
        float Ascent{ 0 };

        explicit operator bool() const
        {
            return Format != nullptr;
        }

        winrt::com_ptr<IDWriteTextLayout> CreateLayout(const wchar_t* text, size_t length) const;

        // One of the fonts formulas are typeset with, at one DIP: their size is in the transform
        // they are drawn with. Empty when its file cannot be loaded. Kept for the process.
        static const RichMathFont& Glyphs(int32_t id);

        // An installed font, which the words within a formula are written in. Style is 1 for
        // bold and 2 for italic. Throws when there is no such font.
        static RichMathFont Text(const std::string& family, int32_t style, int32_t size);
    };
}
