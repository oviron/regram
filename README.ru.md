<div align="center">

<img src="assets/icon-1024.png" alt="Regram" width="128" height="128">

# Regram

**Нативный клиент Telegram для Windows 11 в стиле Fluent Design 2: режим Призрак, сохранённые удалённые сообщения и история правок.**

[English](README.md) · **Русский**

<p>
  <a href="https://github.com/oviron/regram/releases/latest"><img src="https://img.shields.io/github/v/release/oviron/regram?include_prereleases&style=flat-square&color=4C8AD9&logo=github" alt="Последний релиз"></a>
  <a href="https://github.com/oviron/regram/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/oviron/regram/ci.yml?branch=main&style=flat-square&logo=githubactions&logoColor=white&label=CI" alt="Статус CI"></a>
  <a href="https://github.com/oviron/regram/releases/latest"><img src="https://img.shields.io/badge/platform-Windows%2011%20%7C%20.NET%2011-1A2028?style=flat-square&logo=windows11" alt="Платформа"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/oviron/regram?style=flat-square&color=2B6CB0" alt="Лицензия GPL-3.0"></a>
</p>

<p>
  <a href="#возможности">Возможности</a> ·
  <a href="#скриншоты">Скриншоты</a> ·
  <a href="#установка-и-автообновления">Установка</a> ·
  <a href="#риски-и-приватность">Риски и приватность</a> ·
  <a href="#устройство-форка">Архитектура</a> ·
  <a href="#сборка-из-исходников">Сборка</a>
</p>

<br>

<img src="docs/screenshots/regram-hero-dark.png" alt="Regram — интерфейс Fluent 2 Cool Slate на Windows 11" width="840">

</div>

---

Regram — неофициальный нативный клиент Telegram для Windows 11 на базе [TelegramMessenger/Unigram](https://github.com/TelegramMessenger/Unigram) (`Telegram.Modern.slnx`: `.NET 11 + CsWinRT + UWP XAML + TDLib`), вдохновлённый [oviron/taugram](https://github.com/oviron/taugram) и AyuGram. Никакого Electron, Qt или встроенных браузеров — чистый нативный Windows 11 Fluent Design 2 с **MicaAlt**, единым заголовком **44 px** и сланцевой палитрой **Cool Slate**.

Regram ставится рядом с официальным Unigram из Microsoft Store под собственным идентификатором (`38833FF26BA1D.Regram`) и с изолированной локальной базой. Не аффилирован с Telegram.

## Возможности

### Повседневные

Доступны сразу без включения рискованных настроек.

| Функция | Что делает |
|---|---|
| **Нативный UI Windows 11 Fluent 2** | Единый заголовок `44 px` на MicaAlt, приподнятые карточки Cool Slate (`#1A2028` / `#212832` / `#171D24`), компактный рельс папок с 3 px индикатором и типографика `Segoe UI Variable`. |
| **OLED-режим** | Настоящий чёрный `#000000` без Mica и Acrylic. Фиксирует тёмную тему, пока режим включён, и возвращает Cool Slate при выключении. |
| **Автообновление с GitHub** | Проверяет релизы `oviron/regram` на GitHub, сверяет `SHA256SUMS` перед запуском `.msixbundle`/`.msix` и позволяет вручную проверить обновления в **Настройки → Regram**. |
| **ID и дата-центр** | В профилях пользователей, групп и каналов показываются Bot API ID и номер DC с копированием по клику. |
| **Секунды во времени** | Время сообщений отображается в формате `ЧЧ:ММ:СС`. |
| **Скрытие историй** | Убирает полосу историй из списка чатов. |
| **Больше аккаунтов** | Снимает ограничение на количество аккаунтов (>6). |
| **Кубическая кривая громкости** | Плавная регулировка тихих уровней звука (`x³`) при воспроизведении медиа. |

### Опасные

Скрыты за обязательным диалогом подтверждения с 10-секундным таймером (`DangerousFeaturesAllowed`). См. [Риски и приватность](#риски-и-приватность).

| Функция | Что делает |
|---|---|
| **Режим Призрак (Ghost Mode)** | Не отправляет «прочитано», онлайн, «печатает», отметки о прослушивании голосовых/кружков и просмотры каналов. Включается пилюлей **Призрак** в заголовке или по `Ctrl+Shift+G`, поддерживает `ReadOnReply` и отложенную отправку. |
| **Сохранение удалённых** | Отдельная SQLite-база (`RegramDatabase` в режиме WAL) сохраняет удалённые собеседниками сообщения между перезапусками, помечая их бейджем `deleted`, плюс экран просмотра удалённых. |
| **История правок** | Хранит до 50 предыдущих версий изменённых сообщений, доступных из контекстного меню. |
| **Обход защиты контента** | Позволяет копировать текст/медиа и пересылать сообщения чистой копией (без «Переслано от») из защищённых чатов. |
| **Сохранение view-once (`Kept`)** | Сохраняет одноразовые фото и видео локально до истечения без отметки о просмотре (с тройной защитой для секретных чатов). |

### В планах

- **ChatLock** (блокировка чатов через DPAPI + Windows Hello со скрытием из поиска и уведомлений).
- **Редактор цветов и радиуса пузырей** + кастомные иконки Regram.
- **Локальный MCP-сервер** (`127.0.0.1` с Bearer-авторизацией) для ИИ-ассистентов.
- **Дальнейший паритет с Taugram** (переводчики, регулярные фильтры, JSON-инспектор).

Подробный план этапов — в [docs/regram/ROADMAP.md](docs/regram/ROADMAP.md).

## Скриншоты

<div align="center">
<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshots/regram-hero-dark.png" alt="Главное окно Regram" width="420">
      <br><sub><b>Главное окно</b> — единый заголовок 44 px, пилюля Призрак, карточки Cool Slate и бейдж <code>deleted</code></sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshots/regram-settings-dark.png" alt="Настройки Regram" width="420">
      <br><sub><b>Настройки → Regram</b> — Призрак, удалённые, OLED и автообновления с GitHub</sub>
    </td>
  </tr>
</table>
</div>

## Установка и автообновления

**Установка в один клик (Windows x64).** Скачайте `Regram-<version>-win-x64-setup.exe` из [GitHub Releases](https://github.com/oviron/regram/releases/latest), запустите файл и подтвердите запрос прав администратора. Установщик автоматически добавит сертификат подписи в хранилище «Доверенные лица» локального компьютера, установит пакет MSIX и запустит Regram. Regram работает рядом с официальным Unigram и хранит данные отдельно.

**Установка вручную.**

1. Скачайте `.msixbundle` и `SHA256SUMS` из одного релиза.
2. Выполните команду в PowerShell и сравните полученную сумму со строкой для вашего пакета в `SHA256SUMS`.
   ```powershell
   Get-FileHash .\Regram-*.msixbundle -Algorithm SHA256
   ```
3. Если суммы совпадают и Windows доверяет сертификату подписи, откройте `.msixbundle` и нажмите **Установить**.

**Автообновления.** При любом способе установки Regram каждые 6 часов проверяет релизы на GitHub и перед запуском обновления сверяет контрольную сумму загруженного `.msixbundle` с `SHA256SUMS`. Настроить проверку можно в разделе **Настройки → Regram → Обновления**.

## Риски и приватность

- **Правила Telegram:** опасные функции нарушают [Telegram API Terms of Service](https://core.telegram.org/api/terms) и могут привести к ограничению или блокировке аккаунта. Вы используете их на свой риск.
- **Явное согласие:** опасные функции скрыты до подтверждения в модальном окне с 10-секундной задержкой кнопки **Включить**. Решение можно в любой момент отменить в **Настройки → Regram**.
- **Без телеметрии:** вырезаны апстримные ключи аналитики/краш-репортов и каналы облачных обновлений Telegram. Внешний запрос идёт только к `api.github.com/repos/oviron/regram/releases/latest` для проверки обновлений (отключается в настройках).

## Устройство форка

Дифф с апстримным Unigram сведён к минимуму ради лёгкого слияния обновлений:

- Логика Regram живёт в `Telegram/Tau/` (`Core/`, `Database/`, `Themes/`, `UI/`) и `partial class` (`ClientService.Tau.cs`, `Session.Tau.cs`).
- Правки в файлах Unigram — только однострочные хуки с комментарием `// Regram`.
- Строки локализации — в `Telegram/Strings/{en,ru}/TauResources.resw`.
- Юнит-тесты ядра — в `Regram.Tests/` (`387` тестов, выполняются за секунды без UWP/XAML).

## Сборка из исходников

Подробная инструкция по изолированному тулчейну — в [docs/regram/SETUP.md](docs/regram/SETUP.md).

1. Установите **Visual Studio 2026** (`.NET desktop`, `C++ desktop`, `UWP`, Windows 11 SDK `10.0.26100.0`), CMake, PHP и Rust (`rustup`).
2. Клонируйте с сабмодулями:
   ```powershell
   git clone --recursive https://github.com/oviron/regram.git
   ```
3. Скопируйте `Telegram\Constants.Secret.cs.template` в `Telegram\Constants.Secret.cs` и подставьте `ApiId` и `ApiHash` с [my.telegram.org/apps](https://my.telegram.org/apps).
4. Соберите зависимости и проект:
   ```powershell
   .\Bootstrap.ps1 -Arch x64 -Target uwp
   .\bin\build.ps1 -SkipNatives
   ```
5. Запустите тесты:
   ```powershell
   dotnet test Regram.Tests
   ```

## Лицензия

Regram распространяется под лицензией **GNU General Public License v3.0** — см. [LICENSE](LICENSE).  
Основан на [Unigram](https://github.com/TelegramMessenger/Unigram) (Fela Ameghino и контрибьюторы).
