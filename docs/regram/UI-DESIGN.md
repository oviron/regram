# Regram — Спецификация нативного UI Windows 11 Fluent Design 2 (Этап 6)

Единый источник правды для визуального обновления Regram на базе `Telegram.Modern.slnx` (`.NET 11 + CsWinRT + UWP XAML + WinUI 2.8`).

**Принцип:** не тащить macOS Liquid Glass, Electron, Qt или миграцию на WinUI 3 (`Telegram.WinUI.csproj`). Делаем органичный, современный интерфейс Windows 11 24H2 (уровня Проводника, «Параметров» и Microsoft Store), сохраняя **минимальный дифф с апстримом Unigram** (`// Regram` хуки).

---

## 1. Визуальное направление: Unified Titlebar (C) + Cool Slate (B)

### 1.1. Палитра Cool Slate (Концепт B)
- **Окно (MicaAlt):** `#1A2028` (нативный `muxc:BackdropMaterial.ApplyToRootOrPageBackground="True"` на корневом хосте/странице).
- **Карточка списка чатов:** `#212832` (`CornerRadius="8"`, граница `1px` `#FFFFFF12` / `CardStrokeColorDefaultBrush`).
- **Карточка области чата:** `#171D24` (`CornerRadius="8"`, граница `1px` `#FFFFFF12`), спокойный фон по умолчанию без резких дудл-обоев.
- **Пузыри сообщений:** исходящие `#2B5B9E` (акцент `#4C8AD9`), входящие `#232B36`.
- **Совместимость с OLED (`TauOledService`):** при включённом OLED-режиме палитра перекрывается на `#000000` (без Mica/Acrylic), при выключении — возвращается Cool Slate.

### 1.2. Единый заголовок 44px (Концепт C)
- `ExtendViewIntoTitleBar = true`: убираем двойную шапку Unigram (лишнюю полосу над поиском/чатами).
- Одна интегрированная верхняя строка `44px`:
  - **Слева:** иконка Regram + компактная пилюля переключения аккаунтов;
  - **По центру:** Fluent 2 `SearchBox` (`Поиск`);
  - **Справа перед системными кнопками:** заметная статусная пилюля **«Призрак»** (иконка призрака + подпись; нейтральная в обычном состоянии, мягкий индиго-синий акцент при включённом режиме; работает и по `Ctrl+Shift+G`);
  - **Крайний правый угол:** нативные кнопки окна Windows 11 (`—`, `□`, `×`).

### 1.3. Левый рельс, карточки Master/Detail и Taugram-детали
- **Левый рельс папок:** узкий icon-first рельс с чистыми Fluent-иконками (без однотипных контурных рамок папок) и классическим `3px` вертикальным акцентным индикатором слева от активного элемента (`CornerRadius="4"`).
- **Воздух и геометрия:** разделение списка чатов и чата как двух приподнятых карточек (`CornerRadius="8"`, зазор `4–8px`), чёткая типографика `Segoe UI Variable`.
- **Фичи Taugram в Fluent 2:**
  - компактный бейдж `deleted` на сохранённых удалённых сообщениях;
  - индикатор `Kept` для view-once медиа;
  - единый Fluent 2 стиль для `TauDeletedMessagesPopup`, `TauEditHistoryPopup` и `TauConsentPopup` (включая фикс переноса русского заголовка).
- **Идентификация сборки:** поправить `Debug|x64` `AppxManifest.xml`, чтобы `FamilyName` использовал `38833FF26BA1D.Regram` вместо `UnigramExperimental`.

---

## 2. Правила минимального диффа
- Все новые кисти и стили — в `Telegram/Tau/Themes/TauFluentTheme.xaml`.
- В апстримных файлах (`App.xaml`, `MainPage.xaml`, `ChatView.xaml`) — только точечные `// Regram` вставки и привязка ресурсов/стилей, чтобы `git merge upstream/develop` проходил без конфликтов.

---

## 3. Атомарная нарезка задач (готово к запуску на `w1..w3`)

| Задача | Ветка | Непересекающиеся файлы | Суть |
|---|---|---|---|
| **P6.1** | `feat/p6-fluent-theme` | `Telegram/Tau/Themes/TauFluentTheme.xaml`, `Telegram/Tau/Themes/TauOledService.cs`, `Telegram/App.xaml`, `Telegram/Telegram.Modern.csproj` | Палитра Cool Slate, `BackdropMaterial` (MicaAlt), совместимость с OLED, фикс `AppxManifest` FamilyName (`38833FF26BA1D.Regram`) |
| **P6.2** | `feat/p6-unified-shell` | `Telegram/Views/MainPage.xaml`, `Telegram/Views/MainPage.xaml.cs`, `Telegram/Views/Host/TabbedWindow.xaml*`, `Telegram/Strings/*/TauResources.resw` | Единый `44px` TitleBar, пилюля «Призрак», icon-first рельс папок с `3px` индикатором, карточка списка чатов (`CornerRadius="8"`) |
| **P6.3** | `feat/p6-chatview-polish` | `Telegram/Views/ChatView.xaml`, `Telegram/Tau/UI/TauConsentPopup.xaml`, `Telegram/Tau/UI/TauDeletedMessagesPopup.xaml`, `Telegram/Tau/UI/TauEditHistoryPopup.xaml` | Карточка чата и спокойный фон по умолчанию, Fluent 2 композитор и пузыри, стилизация `deleted`/`Kept` и фикс переноса заголовка `TauConsentPopup` |
