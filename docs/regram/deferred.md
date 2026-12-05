# Regram — Бэклог (Deferred / P2–P3)

Задачи и мелкие находки, отложенные согласно правилу Anti-Hydra (`AGENTS.md`).

---

## UI / XAML

- **[P2] Обрезка заголовка в `TauConsentPopup` на русском языке**
  - **Файл:** `Telegram/Tau/UI/TauConsentPopup.xaml` (`ConsentTitle` в `Telegram/Strings/ru/TauResources.resw`)
  - **Симптом:** заголовок `"Предупреждение об опасных функциях"` обрезается справа (`«Предупреждение об опасных ф»`), так как заголовок `ModalPopup` не переносится на следующую строку.
  - **Решение:** задать `TitleTemplate` с `TextWrapping="Wrap"` в `TauConsentPopup.xaml` (или расширить диалог / сократить формулировку).

## Инфраструктура / Ядро / Residuals (Фазы 0–5)

- **[P2] `Debug|x64` `AppxManifest.xml` использует `38833FF26BA1D.UnigramExperimental` вместо `38833FF26BA1D.Regram`**
  - **Файл:** `Telegram/Telegram.Modern.csproj` (строка 216 `<AppxManifest Remove="obj\modern\Package.Alternative.appxmanifest" />`)
  - **Симптом:** `PatchModernAppxManifest` патчит `obj\modern\Package.Alternative.appxmanifest` на `38833FF26BA1D.Regram` / `Regram`, но финальный `AppxManifest.xml` в `bin\modern\x64\Debug\...` берётся из `Package.appxmanifest` (`UnigramExperimental`). Рядом с Store-версией `UnigramPreview` он уже ставится раздельно, но имя/FamilyName стоит довести до `38833FF26BA1D.Regram`.
- **[P2] Ghost Mode авто-офлайн (`OnlineManager.cpp:128` в TDLib)**
  - **Файл:** `Telegram/Services/ClientService.Tau.cs` / `Libraries/tdlib/td/telegram/OnlineManager.cpp:128`
  - **Симптом:** C++ TDLib игнорирует `SetOption("online", false)`, если клиент уже считает себя локально офлайн; принудительный серверный сброс после отправки сообщения нужно проверить на двух живых аккаунтах (при необходимости — точечный патч в `Libraries/tdjson/regram.patch`).
- **[P3] Мелкие UI-остатки Фаз 2–5**
  - **OLED:** 3 `AcrylicBrush` в `App.xaml` (`MenuFlyoutPresenterInAppBackground`, `AcrylicToastFillColorBaseBrush`, `PageSubHeaderBackgroundBrush2`) не сбрасываются при `Theme.Update`.
  - **Удалённые сообщения:** удалённые медиа в ленте отображаются текстовым описанием и пометкой сохранённой копии (без инлайн-превью медиа); при выключении опции уже открытый чат очищается при переоткрытии.
  - **View-Once & Защита:** неистёкшее view-once видео, чей кэш TDLib уже удалил, в отличие от фото/истёкших видео, не подменяется до истечения; пересылка копией игнорирует флаг «убрать подписи»; экран блокировки скриншотов уже открытой галереи обновляется при переоткрытии галереи.
