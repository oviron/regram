# Regram — Бэклог (Deferred / P2–P3)

Задачи и мелкие находки, отложенные согласно правилу Anti-Hydra (`AGENTS.md`).

> Пункты `TauConsentPopup` (перенос русского заголовка) и `AppxManifest.xml` (`Debug|x64` FamilyName `38833FF26BA1D.Regram`) перенесены в [Этап 6 (UI-DESIGN.md)](UI-DESIGN.md).

---

## Инфраструктура / Ядро / Residuals (Фазы 2–5)

- **[P2] Ghost Mode авто-офлайн (`OnlineManager.cpp:128` в TDLib)**
  - **Файл:** `Telegram/Services/ClientService.Tau.cs` / `Libraries/tdlib/td/telegram/OnlineManager.cpp:128`
  - **Симптом:** C++ TDLib игнорирует `SetOption("online", false)`, если клиент уже считает себя локально офлайн; принудительный серверный сброс после отправки сообщения нужно проверить на двух живых аккаунтах (при необходимости — точечный патч в `Libraries/tdjson/regram.patch`).
- **[P3] Мелкие UI-остатки Фаз 2–5**
  - **OLED:** 3 `AcrylicBrush` в `App.xaml` (`MenuFlyoutPresenterInAppBackground`, `AcrylicToastFillColorBaseBrush`, `PageSubHeaderBackgroundBrush2`) не сбрасываются при `Theme.Update`.
  - **Удалённые сообщения:** удалённые медиа в ленте отображаются текстовым описанием и пометкой сохранённой копии (без инлайн-превью медиа); при выключении опции уже открытый чат очищается при переоткрытии.
  - **View-Once & Защита:** неистёкшее view-once видео, чей кэш TDLib уже удалил, в отличие от фото/истёкших видео, не подменяется до истечения; пересылка копией игнорирует флаг «убрать подписи»; экран блокировки скриншотов уже открытой галереи обновляется при переоткрытии галереи.
