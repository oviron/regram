# Regram — Контракт для агентов и разработчиков

Regram — неофициальный клиент Telegram для Windows на базе [TelegramMessenger/Unigram](https://github.com/TelegramMessenger/Unigram) (ветка `Telegram.Modern.slnx`: .NET 11 + CsWinRT + UWP XAML + TDLib), переносящий подходы и функции [oviron/taugram](https://github.com/oviron/taugram).

## Среда и команды сборки
Перед работой в любой сессии активируйте изолированный тулчейн (не меняет системный `PATH`):
```powershell
. D:\dev\regram-workspace\_tools\env.ps1
```
- **Первичная подготовка зависимостей (уже выполнена):**
  `.\Bootstrap.ps1 -Arch x64 -Target uwp` — **не** запускать повторно, если не менялись `.vcxproj`/TDLib/vcpkg.
- **Быстрая Debug-сборка (через семафор слотов!):**
  `.\bin\build.ps1 -SkipNatives` (Debug|x64, без пересборки уже собранных нативных C++ проектов; без `-SkipNatives` — только если менялись `.vcxproj`/IDL/Rust).
- **Release MSIX (только по запросу/релизу, не в inner-loop):**
  `.\bin\slot.ps1 heavy -- pwsh -File .\Build.Modern.ps1 -Platform x64 -Identity Alternative`
- **Быстрый цикл тестов Regram (`2–5 с`, без UWP/XAML сборки):**
  `.\bin\slot.ps1 test -- dotnet test Regram.Tests`
  *(Батчинг сборок: `.\bin\build.ps1 -SkipNatives` запускать **только в корневом checkout `main`** — не чаще 1 раза на `main` после закрытия этапа/фикса; внутри `.worktrees/w1..w3` `build.ps1` не запускать, т.к. git worktrees не содержат 12 сабмодулей `Libraries/*`.)*
- **CLI рабочих и ОТК:** для Claude Code использовать только **`tcclaude`** (не голый `claude`).

> Примечание: в репозитории включены апстримные `.claude/hooks/*.ps1` (требуют `pwsh` из `_tools\pwsh`). Для коммита новых/изменённых доков используйте `AGENTS.md` и `docs/**`.

## Архитектурные правила (минимальный дифф с апстримом)
1. **Маркер `// Regram`:** каждая правка в апстримном файле помечается комментарием `// Regram` и сводится к однострочному вызову/проверке флага.
2. **Свой код отдельно:** новая логика живёт в `Telegram/Tau/` (`Core/`, `Database/`, `ChatLock/`, `Themes/`, `MCP/`, `UI/`), а расширения апстримных классов — в `partial class` (`Telegram/Services/ClientService.Tau.cs`, `Telegram/Services/Session.Tau.cs`).
3. **Разрезка «горячих» файлов:**
   - Локализация Regram — только в `Telegram/Strings/TauResources.resw` (не трогать общий `Resources.resw` без крайней необходимости).
   - Правки C++ TDLib (только если нельзя решить в C#) оформляются патчем `Libraries/tdjson/regram.patch` поверх `tdjson.patch`.
4. **Безопасное vs Опасное:** опасные функции (Призрак, сохранение удалённых, история правок, обход защиты контента, игнорирование view-once) работают **строго** при `dangerousFeaturesAllowed && featureFlag`.
5. **Zero-leak startup:** `TauSettings` читаются синхронно до старта `ClientService` / `SetTdlibParameters`; при активном призраке первый сетевой кадр не должен отправлять `online = true`.
6. **Не делаем:** вырезание sponsored messages, «локальный Premium», подглядывание онлайна через исключения приватности.

## Правила процесса («Стройка»)
- **1 задача = 1 ветка = 1 PR.** Рабочие сидят только в `.worktrees/w1..w3` (создаются `.\bin\worktree-init.ps1`), никогда не редактируют основной checkout.
- **Один писатель:** Комендант владеет очередью/лейблами, Прораб — кодом и `merge-lock`. Связь — атомарными JSON в `.pipeline/inbox/pending/` и `.pipeline/outbox/pending/`.
- **3-Tier фильтр решений:**
  - `Tier 0` (хелперы, рефакторинг, структура внутри фичи) — решает Рабочий.
  - `Tier 1` (механический пробел в доке без смены UX/политик) — мини-коммит/PR в док, затем код.
  - `Tier 2` (UX, приватность, безопасность, необратимые схемы, лицензирование) — пуш черновика, освобождение worktree, метка `waiting:owner`, вопрос Заказчику.
- **Anti-Hydra:** попутные мелкие находки (`P2/P3`) писать в секцию `Residuals` PR или `docs/regram/deferred.md`, **не** создавать из них новые задачи автоматически.
- **Planted Defects Guard:** для `risk:high` перед подсадкой тестового бага создать `.pipeline/defects/<slot>.json`. Хук `.githooks/pre-commit` заблокирует коммит, пока маркер не удалён.

См. также: [docs/agents/pipeline.md](docs/agents/pipeline.md), [docs/agents/review.md](docs/agents/review.md), [docs/regram/ROADMAP.md](docs/regram/ROADMAP.md), [docs/regram/UI-DESIGN.md](docs/regram/UI-DESIGN.md), [docs/regram/SETUP.md](docs/regram/SETUP.md).
