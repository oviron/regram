# Локальный конвейер Regram на Windows 11 («Стройка» Парето 80/20)

Адаптация схемы «Комендант — Прораб — Рабочие — Советник» под Windows 11, `.NET 10/11 + UWP + TDLib` и локальную машину (`Ryzen 7 9800X3D`, 8 ядер / 31 ГБ RAM).

```mermaid
flowchart LR
  Owner["Заказчик (Человек)"] -->|"Задачи, Tier-2 решения"| Com["Комендант (Antigravity / Gemini, /schedule 30м)"]
  Com -->|"inbox/pending: разблокировки, P0, ревью main"| Lead["Прораб (Claude Opus medium, корень regram)"]
  Lead -->|"outbox/pending: парковки, дочерние задачи"| Com
  Com -->|"Дашборд 1..N с контекстом"| Owner
  Lead -->|"1 worktree = 1 задача"| W1["Рабочие W1..W3 (Claude Sonnet/Opus в .worktrees/w1..w3)"]
  W1 <-->|"Pre-code и R1..R2 ревью"| Adv["Советник / ОТК (Codex CLI)"]
  W1 -->|"git push + выход"| PR["PR / ветка"]
  PR -->|"supervisor.mjs (60с)"| Com
  Lead -->|"bin/slot.ps1 merge"| Main["main"]
```

---

## 1. Роли, границы и целевой баланс (10 / 45 / 45)

| Роль | Модель / инструмент | Где работает | Что делает | Жёсткий запрет |
|---|---|---|---|---|
| **Комендант (~10%)** | Antigravity / Gemini | Отдельная сессия / оркестратор | Нарезает этапы на атомарные задачи с непересекающимися файлами (`1 задача = 1 PR`), держит пул `2–3` воркеров (`claude` + `codex`), назначает кросс-семейное ревью (`claude` ↔ `codex`), сливает готовое через `bin\slot.ps1 merge`, даёт короткий дашборд `1..N` | **Не пишет продуктовый код**, не держит в контексте длинные логи и не принимает Tier-2 решения за человека |
| **Рабочие + ОТК UI (~45%)** | `tcclaude` (Claude Code via teamclaude) | `.worktrees/w1..w3` | Реализует UI/XAML/UWP-срезы (Consent Modal, `Settings → Regram`, темы/OLED, отображение удалённых, история правок, контекстные меню, пересылка копией) + ревьюит PR от Codex | Не трогает основной checkout, не запускает `build.ps1` в worktree (только `dotnet test Regram.Tests`) и не использует голый `claude` |
| **Рабочие + ОТК Ядра (~45%)** | `codex` (Codex CLI) | `.worktrees/w1..w3` | Реализует ядро, данные, перехватчики и юнит-тесты (ребрендинг и отключение апдейтеров, синхронный `TauSettings`, `Regram.Tests`, `ClientService.Tau.cs` Ghost Mode, sidecar SQLite `RegramDatabase`, обход защиты/view-once) + ревьюит PR от Claude | Не придирается к вкусу/стилю, не правит UI-разметку без задачи |
| **Прораб (опционально)** | `claude` (Opus + medium) | Корень `D:\dev\regram-workspace\regram` | При работе через tmux/терминал — разбирает `.pipeline/inbox/pending/` и ведёт `merge-lock` вместо прямого запуска воркеров Комендантом | Не пишет крупные фичи руками и не ждёт сборки в sleep-цикле |

---

## 2. Платформенные механизмы Windows 11

### 2.1. Изолированная среда (`_tools\env.ps1`)
Все CLI-инструменты локализованы в `D:\dev\regram-workspace\_tools\`, чтобы не засорять систему:
- `cmake` (>= 4.4), `php`, `pwsh` 7, `rustup`/`cargo`, `vs` (VS 2026 Community).
- В начале сессии любого воркера: `. D:\dev\regram-workspace\_tools\env.ps1 -Quiet`.

### 2.2. Windows-семафор `bin\slot.ps1` (вместо `lockf`)
Использует именованные `System.Threading.Mutex` ядра Windows (если процесс упал/убит, ОС автоматически освобождает мьютекс):
- `build` / `heavy` = **1 слот** (MSBuild + ILC NativeAOT + C++ TDLib насыщают все 8 ядер и RAM; параллельная сборка в двух worktree загонит машину в своп).
- `merge` = **1 слот** (сериализованный `merge-train` в `main`).
- `ui` = **1 слот** (UI/скриншот-проверки одного инстанса приложения).
- `test` = **2 слота** (лёгкие C# юнит-тесты `Regram.Tests`).

### 2.3. Worktree и NTFS Junctions (`bin\worktree-init.ps1`)
Сборка `vcpkg_installed` и `Libraries\tdjson\x64-uwp` весит гигабайты и собирается >1 часа. Скрипт `.\bin\worktree-init.ps1`:
- Создаёт `.worktrees/w1..w3` в режиме `--detach`.
- Вешает **NTFS Junctions (`mklink /J`)** на корневые `vcpkg_installed`, `Libraries\tdjson\*-uwp`, `Libraries\wallet-engine` и `Libraries\nova-safe\target`.
- Копирует gitignored `Telegram\Constants.Secret.cs`.
- Если задача меняет `Libraries/tdjson/regram.patch`, пересборка TDLib идёт отдельно в корневом слоте `heavy`.

### 2.4. Атомарная почта и 60с-наблюдатель
- **Связь между ролями:** обмен событиями идёт JSON-файлами в `.pipeline/inbox/pending/` и `.pipeline/outbox/pending/`. Запись всегда идёт во временный файл с последующим `rename` (Move), разбор — перенос в `done/`.
- **Наблюдатель за \$0 (`.pipeline/supervisor.mjs`):**
  ```powershell
  Start-Process node -ArgumentList ".pipeline\supervisor.mjs" -WindowStyle Hidden
  ```
  Раз в 60 секунд проверяет открытые PR и Issues с метками `agent-ready` / `waiting:owner` через `gh` и складывает событие в `.pipeline/inbox/pending/` **только при изменении состояния**.

### 2.5. Формат дашборда Коменданта
Короткая сводка раз в тик или по запросу:
1. **Статус `main`:** последний коммит, статус сборки, активные слоты `W1..W3`.
2. **Влито за цикл:** 1 строка на PR простыми словами.
3. **Ресурсы машины:** свободная RAM и место на `D:`.
4. **`ЖДЁТ ТВОЕГО РЕШЕНИЯ`:** пронумерованный список `1.`, `2.` с 1–2 строками контекста и рекомендацией (чтобы отвечать `1А, 2 ок`).

### 2.6. Экономия сборок и автономность
1. **Быстрый цикл на `Regram.Tests`:** вся чистая бизнес-логика (`TauSettings`, `ConsentState`, `GhostGuard`, `RegramDatabase`, политики удаления/защиты) тестируется через `.\bin\slot.ps1 test -- dotnet test Regram.Tests` за 2–5 секунд без запуска MSBuild.
2. **Батчинг UWP-сборки:** `.\bin\build.ps1 -SkipNatives` (Debug|x64) запускается максимум 1 раз перед принятием UWP/XAML PR и 1 раз на `main` после закрытия фазы. `Bootstrap.ps1`, пересборка нативных C++ `.vcxproj` и NativeAOT `Build.Modern.ps1` в цикле фич **запрещены**.
3. **Автономность без UAC:** агенты не запускают команды, требующие UAC. Если встретился реальный Tier-2 блокер или админ-требование — задача паркуется с меткой `waiting:owner`, worktree освобождается, а пул сразу берёт следующую `agent-ready` задачу.
