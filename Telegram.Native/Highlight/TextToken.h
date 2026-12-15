#pragma once

#include "Highlight/TextToken.g.h"

namespace winrt::Telegram::Native::Highlight::implementation
{
    struct TextToken : TextTokenT<TextToken, winrt::Telegram::Native::Highlight::Token>
    {
        TextToken(hstring value);

        hstring Value();

        hstring ToString();

    private:
        hstring m_value;
    };
}
