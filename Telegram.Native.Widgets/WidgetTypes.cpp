#include "pch.h"
#include "WidgetTypes.h"
#if __has_include("WidgetTheme.g.cpp")
#include "WidgetTheme.g.cpp"
#endif
#if __has_include("WidgetOptions.g.cpp")
#include "WidgetOptions.g.cpp"
#endif
#if __has_include("WidgetStorageCommit.g.cpp")
#include "WidgetStorageCommit.g.cpp"
#endif
#if __has_include("WidgetRequest.g.cpp")
#include "WidgetRequest.g.cpp"
#endif
#if __has_include("WidgetWalletCall.g.cpp")
#include "WidgetWalletCall.g.cpp"
#endif

namespace winrt::Telegram::Native::Widgets::implementation
{
    TgwBytes EngineText::Text(hstring const& value)
    {
        auto const& text = m_strings.emplace_back(to_string(value));
        return { reinterpret_cast<const uint8_t*>(text.data()), text.size() };
    }

    TgwBytes EngineText::Optional(hstring const& value)
    {
        return value.empty() ? TgwBytes{} : Text(value);
    }

    void EngineText::Map(Windows::Foundation::Collections::IMap<hstring, hstring> const& map, const TgwPair*& pairs, size_t& count)
    {
        auto& list = m_pairs.emplace_back();
        for (auto const& pair : map)
        {
            list.push_back({ Text(pair.Key()), Text(pair.Value()) });
        }

        pairs = list.data();
        count = list.size();
    }

    TgwTheme WidgetTheme::ToEngine(EngineText& text) const
    {
        TgwTheme theme{};
        theme.dark = m_colorScheme == L"dark";
        text.Map(m_params, theme.params, theme.param_count);
        theme.button_background = text.Optional(m_buttonBackground);
        theme.button_text = text.Optional(m_buttonForeground);
        theme.button_radius = text.Optional(m_buttonRadius);
        theme.button_font = text.Optional(m_buttonFont);
        theme.button_padding = text.Optional(m_buttonPadding);
        theme.button_height = text.Optional(m_buttonHeight);
        theme.button_pressed_opacity = m_buttonPressedOpacity;
        theme.button_disabled_opacity = m_buttonDisabledOpacity;
        theme.text_font_size = m_textFontSize;
        theme.text_line_height = m_textLineHeight;
        theme.text_padding = text.Optional(m_textPadding);
        return theme;
    }

    TgwOptions WidgetOptions::ToEngine(EngineText& text) const
    {
        TgwOptions options{};
        options.width = m_width;
        options.dpr = m_dpr;
        options.locale = text.Optional(m_locale);
        options.stopped_label = text.Optional(m_stoppedLabel);
        text.Map(m_local, options.local_storage, options.local_storage_count);
        text.Map(m_session, options.session_storage, options.session_storage_count);
        // "" is how the bot clears a field, and none for the widget either way.
        options.chat_data = text.Optional(m_chatData);
        options.public_data = text.Optional(m_publicData);
        options.safe_area = implementation::ToEngine(m_contentSafeArea);
        options.is_copy = m_isCopy;
        options.can_query = m_canQuery;
        options.background_query = m_backgroundQuery;
        options.has_wallet = m_wallet;
        options.chat_type = text.Text(m_chatType);
        options.viewer_id = m_viewerId;
        options.viewer_first_name = text.Optional(m_viewerFirstName);
        options.viewer_last_name = text.Optional(m_viewerLastName);
        options.viewer_username = text.Optional(m_viewerUsername);
        options.viewer_is_premium = m_viewerIsPremium;
        return options;
    }

    void WidgetResponder::Complete(hstring const& result)
    {
        if (result.empty())
        {
            Settle(TGW_ANSWERED);
        }
        else
        {
            auto text = to_string(result);
            Settle(TGW_ANSWERED, &text);
        }
    }

    void WidgetResponder::Fail(Telegram::Native::Widgets::WidgetRequestFailure failure)
    {
        // The engine turns Rejected and BadRequest into FAILED for a plain request.
        switch (failure)
        {
        case Telegram::Native::Widgets::WidgetRequestFailure::Timeout: Settle(TGW_TIMEOUT); break;
        case Telegram::Native::Widgets::WidgetRequestFailure::RateLimited: Settle(TGW_RATE_LIMITED); break;
        case Telegram::Native::Widgets::WidgetRequestFailure::Rejected: Settle(TGW_REJECTED); break;
        case Telegram::Native::Widgets::WidgetRequestFailure::BadRequest: Settle(TGW_BAD_REQUEST); break;
        default: Settle(TGW_FAILED); break;
        }
    }

    void WidgetResponder::Settle(int32_t failure, const std::string* result)
    {
        Respond respond;
        {
            std::lock_guard guard(m_lock);
            respond = std::move(m_respond);
            m_respond = nullptr;
        }

        if (respond)
        {
            respond(failure, result);
        }
    }

    TgwSafeArea ToEngine(Telegram::Native::Widgets::WidgetContentSafeArea const& area)
    {
        return { area.Top, area.Right, area.Bottom, area.Left, area.CornerLeft, area.CornerRight };
    }
}
