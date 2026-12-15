#include "pch.h"
#include "TextToken.h"
#if __has_include("TextToken.g.cpp")
#include "TextToken.g.cpp"
#endif

namespace winrt::Telegram::Native::Highlight::implementation
{
    TextToken::TextToken(hstring value)
        : m_value(value)
    {

    }

    hstring TextToken::Value()
    {
        return m_value;
    }

    hstring TextToken::ToString()
    {
        return L"TextToken \"" + m_value + L"\"";
    }
}
