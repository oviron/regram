# Regram — Бэклог (Deferred / P2–P3)

Задачи и мелкие находки, отложенные согласно правилу Anti-Hydra (`AGENTS.md`).

---

## UI / XAML

- **[P2] Обрезка заголовка в `TauConsentPopup` на русском языке**
  - **Файл:** `Telegram/Tau/UI/TauConsentPopup.xaml` (`ConsentTitle` в `Telegram/Strings/ru/TauResources.resw`)
  - **Симптом:** заголовок `"Предупреждение об опасных функциях"` обрезается справа (`«Предупреждение об опасных ф»`), так как заголовок `ModalPopup` не переносится на следующую строку.
  - **Решение:** задать `TitleTemplate` с `TextWrapping="Wrap"` в `TauConsentPopup.xaml` (или расширить диалог / сократить формулировку).
