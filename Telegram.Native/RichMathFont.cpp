#include "pch.h"
#include "RichMathFont.h"

#include "AppModelPaths.h"

#include <tmath.h>

#include <cfloat>
#include <map>
#include <mutex>

namespace winrt::Telegram::Native
{
    namespace
    {
        constexpr int32_t StyleBold = 1;
        constexpr int32_t StyleItalic = 2;

        IDWriteFactory* Factory()
        {
            // Never released, like everything static here: at exit DirectWrite may be gone first.
            static IDWriteFactory* factory = []
                {
                    winrt::com_ptr<IDWriteFactory> value;
                    winrt::check_hresult(DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory), reinterpret_cast<IUnknown**>(value.put())));
                    return value.detach();
                }();

            return factory;
        }

        // A collection of the one font file whose path is the key.
        struct FileEnumerator : winrt::implements<FileEnumerator, IDWriteFontFileEnumerator>
        {
            FileEnumerator(IDWriteFactory* factory, std::wstring path)
                : m_path(std::move(path))
            {
                m_factory.copy_from(factory);
            }

            HRESULT __stdcall MoveNext(BOOL* hasCurrentFile) noexcept override
            {
                *hasCurrentFile = FALSE;

                if (m_moved)
                {
                    m_current = nullptr;
                    return S_OK;
                }

                m_moved = true;

                const HRESULT hr = m_factory->CreateFontFileReference(m_path.c_str(), nullptr, m_current.put());
                *hasCurrentFile = SUCCEEDED(hr);
                return hr;
            }

            HRESULT __stdcall GetCurrentFontFile(IDWriteFontFile** fontFile) noexcept override
            {
                if (m_current == nullptr)
                {
                    return E_FAIL;
                }

                m_current.copy_to(fontFile);
                return S_OK;
            }

        private:
            winrt::com_ptr<IDWriteFactory> m_factory;
            winrt::com_ptr<IDWriteFontFile> m_current;
            std::wstring m_path;
            bool m_moved{ false };
        };

        struct CollectionLoader : winrt::implements<CollectionLoader, IDWriteFontCollectionLoader>
        {
            HRESULT __stdcall CreateEnumeratorFromKey(IDWriteFactory* factory, void const* key, UINT32 keySize, IDWriteFontFileEnumerator** enumerator) noexcept override
            try
            {
                std::wstring path(static_cast<const wchar_t*>(key), keySize / sizeof(wchar_t));
                winrt::make<FileEnumerator>(factory, std::move(path)).copy_to(enumerator);
                return S_OK;
            }
            catch (...)
            {
                return winrt::to_hresult();
            }
        };

        IDWriteFontCollectionLoader* Loader()
        {
            static IDWriteFontCollectionLoader* loader = []
                {
                    auto value = winrt::make<CollectionLoader>();
                    winrt::check_hresult(Factory()->RegisterFontCollectionLoader(value.get()));
                    return value.detach();
                }();

            return loader;
        }

        RichMathFont Create(IDWriteFont* font, IDWriteFontCollection* collection, const wchar_t* family, float size)
        {
            RichMathFont result;

            winrt::check_hresult(Factory()->CreateTextFormat(family, collection, font->GetWeight(), font->GetStyle(), font->GetStretch(), size, L"en-us", result.Format.put()));

            DWRITE_FONT_METRICS metrics;
            font->GetMetrics(&metrics);

            result.Ascent = size * metrics.ascent / metrics.designUnitsPerEm;
            return result;
        }

        std::wstring FamilyName(IDWriteFontFamily* family)
        {
            winrt::com_ptr<IDWriteLocalizedStrings> names;
            winrt::check_hresult(family->GetFamilyNames(names.put()));

            UINT32 index = 0;
            BOOL exists = FALSE;
            names->FindLocaleName(L"en-us", &index, &exists);

            if (!exists)
            {
                index = 0;
            }

            UINT32 length = 0;
            winrt::check_hresult(names->GetStringLength(index, &length));

            std::wstring name(length, L'\0');
            winrt::check_hresult(names->GetString(index, name.data(), length + 1));
            return name;
        }

        RichMathFont Load(const std::wstring& path)
        {
            winrt::com_ptr<IDWriteFontCollection> collection;
            winrt::check_hresult(Factory()->CreateCustomFontCollection(Loader(), path.c_str(), (UINT32)(path.size() * sizeof(wchar_t)), collection.put()));

            winrt::com_ptr<IDWriteFontFamily> family;
            winrt::check_hresult(collection->GetFontFamily(0, family.put()));

            // DirectWrite lists the styles it can fake next to the one the file holds.
            for (UINT32 i = 0; i < family->GetFontCount(); i++)
            {
                winrt::com_ptr<IDWriteFont> font;
                winrt::check_hresult(family->GetFont(i, font.put()));

                if (font->GetSimulations() == DWRITE_FONT_SIMULATIONS_NONE)
                {
                    return Create(font.get(), collection.get(), FamilyName(family.get()).c_str(), 1);
                }
            }

            winrt::throw_hresult(DWRITE_E_NOFONT);
        }
    }

    winrt::com_ptr<IDWriteTextLayout> RichMathFont::CreateLayout(const wchar_t* text, size_t length) const
    {
        winrt::com_ptr<IDWriteTextLayout> layout;
        winrt::check_hresult(Factory()->CreateTextLayout(text, (UINT32)length, Format.get(), FLT_MAX, FLT_MAX, layout.put()));
        return layout;
    }

    const RichMathFont& RichMathFont::Glyphs(int32_t id)
    {
        static std::mutex lock;
        static auto& fonts = *new std::map<int32_t, RichMathFont>();

        std::lock_guard guard(lock);

        const auto found = fonts.find(id);
        if (found != fonts.end())
        {
            return found->second;
        }

        RichMathFont font;

        size_t length = 0;
        const auto file = tmath_font_file(id, &length);

        if (file != nullptr)
        {
            try
            {
                // The app keeps these in a folder of its own, not in the ones tmath names.
                const std::string_view path(reinterpret_cast<const char*>(file), length);
                const auto name = winrt::to_hstring(path.substr(path.rfind('/') + 1));

                font = Load(std::wstring(AppModel::InstalledPath() + L"\\Assets\\Fonts\\Math\\" + name));
            }
            catch (...)
            {
            }
        }

        return fonts.emplace(id, std::move(font)).first->second;
    }

    RichMathFont RichMathFont::Text(const std::string& family, int32_t style, int32_t size)
    {
        const winrt::hstring name = family == "Serif"
            ? L"Times New Roman"
            : family == "SansSerif"
            ? L"Segoe UI"
            : winrt::to_hstring(family);

        winrt::com_ptr<IDWriteFontCollection> collection;
        winrt::check_hresult(Factory()->GetSystemFontCollection(collection.put(), FALSE));

        UINT32 index = 0;
        BOOL exists = FALSE;
        winrt::check_hresult(collection->FindFamilyName(name.c_str(), &index, &exists));

        if (!exists)
        {
            winrt::throw_hresult(DWRITE_E_NOFONT);
        }

        winrt::com_ptr<IDWriteFontFamily> found;
        winrt::check_hresult(collection->GetFontFamily(index, found.put()));

        winrt::com_ptr<IDWriteFont> font;
        winrt::check_hresult(found->GetFirstMatchingFont(
            (style & StyleBold) ? DWRITE_FONT_WEIGHT_BOLD : DWRITE_FONT_WEIGHT_REGULAR,
            DWRITE_FONT_STRETCH_NORMAL,
            (style & StyleItalic) ? DWRITE_FONT_STYLE_ITALIC : DWRITE_FONT_STYLE_NORMAL,
            font.put()));

        if (font->GetSimulations() != DWRITE_FONT_SIMULATIONS_NONE)
        {
            winrt::throw_hresult(DWRITE_E_NOFONT);
        }

        return Create(font.get(), nullptr, name.c_str(), (float)size);
    }
}
