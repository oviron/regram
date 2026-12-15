#include "pch.h"
#include "SyntaxToken.h"
#include "SyntaxLanguage.h"
#include "TextToken.h"
#if __has_include("Highlight/SyntaxToken.g.cpp")
#include "Highlight/SyntaxToken.g.cpp"
#endif

#include <memory>
#include <vector>

namespace winrt::Telegram::Native::Highlight::implementation
{
    namespace
    {
        std::string_view ToView(const prisma_str& value)
        {
            return { value.data, value.length };
        }
    }

    SyntaxToken::SyntaxToken(hstring type, hstring alias, IVector<winrt::Telegram::Native::Highlight::Token> children)
        : m_type(type)
        , m_alias(alias)
        , m_children(children)
    {
    }

    hstring SyntaxToken::Type()
    {
        return m_type;
    }

    hstring SyntaxToken::Alias()
    {
        return m_alias;
    }

    IVector<winrt::Telegram::Native::Highlight::Token> SyntaxToken::Children()
    {
        return m_children;
    }

    hstring SyntaxToken::ToString()
    {
        return L"SyntaxToken { " + m_type + L" }";
    }



    IAsyncOperation<winrt::Telegram::Native::Highlight::SyntaxToken> SyntaxToken::TokenizeAsync(hstring language, hstring coddiri)
    {
        winrt::apartment_context ui_thread;
        co_await winrt::resume_background();

        auto tokens = Tokenize(language, coddiri);

        co_await ui_thread;
        co_return tokens;
    }

    const prisma_highlighter* SyntaxToken::Highlighter()
    {
        static const prisma_highlighter* highlighter = []() -> const prisma_highlighter*
            {
                FILE* file;
                _wfopen_s(&file, L"Assets\\grammars.dat", L"rb");
                if (file == NULL)
                {
                    return nullptr;
                }

                fseek(file, 0, SEEK_END);
                std::vector<uint8_t> grammars(ftell(file));
                fseek(file, 0, SEEK_SET);
                const size_t length = fread(grammars.data(), 1, grammars.size(), file);
                fclose(file);

                return prisma_highlighter_new(grammars.data(), length);
            }();

        return highlighter;
    }

    IVector<winrt::Telegram::Native::Highlight::SyntaxLanguage> SyntaxToken::Languages()
    {
        struct Group
        {
            prisma_language language;
            std::vector<hstring> aliases;
        };

        const auto highlighter = Highlighter();
        const size_t count = highlighter != nullptr ? prisma_language_count(highlighter) : 0;

        std::vector<Group> groups;

        // Where the group of each language is in the list above.
        std::vector<size_t> positions(count);

        for (size_t i = 0; i < count; i++)
        {
            prisma_language language;
            prisma_language_at(highlighter, i, &language);

            if (language.group == i)
            {
                positions[i] = groups.size();
                groups.push_back({ language, {} });
            }
            else
            {
                groups[positions[language.group]].aliases.push_back(winrt::to_hstring(ToView(language.name)));
            }
        }

        std::vector<winrt::Telegram::Native::Highlight::SyntaxLanguage> languages;
        languages.reserve(groups.size());

        for (auto& group : groups)
        {
            languages.push_back(winrt::make<SyntaxLanguage>(winrt::to_hstring(ToView(group.language.name)), winrt::to_hstring(ToView(group.language.display_name)), winrt::single_threaded_vector<hstring>(std::move(group.aliases)).GetView()));
        }

        return winrt::single_threaded_vector<winrt::Telegram::Native::Highlight::SyntaxLanguage>(std::move(languages));
    }

    hstring SyntaxToken::GetLanguageName(hstring languageCode)
    {
        const auto highlighter = Highlighter();
        if (highlighter == nullptr)
        {
            return languageCode;
        }

        const auto language = winrt::to_string(languageCode);
        return winrt::to_hstring(ToView(prisma_language_name(highlighter, language.data(), language.size())));
    }

    winrt::Telegram::Native::Highlight::SyntaxToken SyntaxToken::Tokenize(hstring language, hstring coddiri)
    {
        const auto highlighter = Highlighter();
        if (highlighter == nullptr)
        {
            auto children = winrt::single_threaded_vector<winrt::Telegram::Native::Highlight::Token>({ winrt::make<TextToken>(coddiri) });
            return winrt::make<SyntaxToken>(language, L"alias", children);
        }

        const auto text = winrt::to_string(coddiri);
        const auto name = winrt::to_string(language);

        const std::unique_ptr<prisma_tokens, decltype(&prisma_tokens_free)> tokens(prisma_tokenize(highlighter, text.data(), text.size(), name.data(), name.size()), &prisma_tokens_free);

        return winrt::make<SyntaxToken>(language, L"alias", Wrap(prisma_tokens_data(tokens.get()), 0, prisma_tokens_count(tokens.get()), text));
    }

    IVector<winrt::Telegram::Native::Highlight::Token> SyntaxToken::Wrap(const prisma_token* tokens, size_t begin, size_t end, std::string_view text)
    {
        std::vector<winrt::Telegram::Native::Highlight::Token> children;

        for (size_t i = begin; i < end; i = tokens[i].end)
        {
            const auto& token = tokens[i];

            if (token.type.data != nullptr)
            {
                children.push_back(winrt::make<SyntaxToken>(winrt::to_hstring(ToView(token.type)), winrt::to_hstring(ToView(token.alias)), Wrap(tokens, i + 1, token.end, text)));
            }
            else
            {
                children.push_back(winrt::make<TextToken>(winrt::to_hstring(text.substr(token.start, token.length))));
            }
        }

        return winrt::single_threaded_vector<winrt::Telegram::Native::Highlight::Token>(std::move(children));
    }
}
