#pragma once

#include "Highlight/SyntaxToken.g.h"

#include <prisma.h>

#include <winrt/Windows.Foundation.Collections.h>

using namespace winrt::Windows::Foundation;
using namespace winrt::Windows::Foundation::Collections;

namespace winrt::Telegram::Native::Highlight::implementation
{
    struct SyntaxToken : SyntaxTokenT<SyntaxToken, winrt::Telegram::Native::Highlight::Token>
    {
        SyntaxToken(hstring type, hstring alias, IVector<winrt::Telegram::Native::Highlight::Token> children);

        hstring Type();
        hstring Alias();

        IVector<winrt::Telegram::Native::Highlight::Token> Children();

        hstring ToString();



        static IVector<winrt::Telegram::Native::Highlight::SyntaxLanguage> Languages();

        static hstring GetLanguageName(hstring languageCode);

        static winrt::Telegram::Native::Highlight::SyntaxToken Tokenize(hstring language, hstring coddiri);
        static IAsyncOperation<winrt::Telegram::Native::Highlight::SyntaxToken> TokenizeAsync(hstring language, hstring coddiri);

    private:
        hstring m_type;
        hstring m_alias;
        IVector<winrt::Telegram::Native::Highlight::Token> m_children;

        // Null when the grammars cannot be read. Kept for the process.
        static const prisma_highlighter* Highlighter();

        static IVector<winrt::Telegram::Native::Highlight::Token> Wrap(const prisma_token* tokens, size_t begin, size_t end, std::string_view text);
    };
}

namespace winrt::Telegram::Native::Highlight::factory_implementation
{
    struct SyntaxToken : SyntaxTokenT<SyntaxToken, implementation::SyntaxToken>
    {
    };
}
