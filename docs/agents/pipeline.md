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

## 1. Четыре роли и границы

| Роль | Модель / инструмент | Где работает | Что делает | Жёсткий запрет |
|---|---|---|---|---|
| **Комендант** | Antigravity / Gemini (крон раз в 30 мин через `/schedule`) | Отдельная сессия / чат | Триаж GitHub Issues (`agent-ready`, `in-progress`, `waiting:owner`, `risk:*`), снятие блокировок после ответа Заказчика, чистка зависших слотов/worktree, короткий дашборд `1..N` | Не пишет продуктовый код и не принимает Tier-2 решения за человека |
| **Прораб** | `claude` (Opus + medium) | Корень `D:\dev\regram-workspace\regram` (Windows Terminal) | Разбирает `.pipeline/inbox/pending/`, держит пул `2–3` воркеров, арбитрирует замечания Советника, сливает готовое в `main` через `merge`-слот | Не пишет крупные фичи руками и не ждёт сборки/CI в sleep-цикле |
| **Рабочие (`W1..W3`)** | `claude` (Sonnet medium для `low/medium`, Opus high для `high`) | `.worktrees/w1..w3` | Берут 1 задачу → активируют `_tools\env.ps1` → собирают/тестируют через `bin\slot.ps1` → проходят Советника → пушат ветку/PR и **сразу выходят** | Не трогают основной checkout |
| **Советник (ОТК)** | `codex` CLI (другое семейство моделей) | Вызов на spec + `git diff` | Pre-code check (`risk:high`) и diff-ревью строго по ТЗ и инвариантам | Не придирается к вкусу/стилю, не читает пересказ Прораба |

---

## 2. Платформенные механизмы Windows 11

### 2.1. Изолированная среда (`_tools\env.ps1`)
Все CLI-инструменты локализованы в `D:\dev\regram-workspace\_tools\`, чтобы не засорять систему:
- `cmake` (>= 4.4), `php`, `pwsh` 7, `rustup`/`cargo`, опционально `vs` (BuildTools 2026).
- В начале сессии Прораба или Рабочего: `. D:\dev\regram-workspace\_tools\env.ps1 -Quiet`.

### 2.2. Windows-семафор `bin\slot.ps1` (вместо `lockf`)
Использует именованные `System.Threading.Mutex` ядра Windows (если процесс упал/убит, ОС автоматически освобождает мьютекс):
- `build` / `heavy` = **1 слот** (MSBuild + ILC NativeAOT + C++ TDLib насыщают все 8 ядер и RAM; параллельная сборка в двух worktree загонит машину в своп).
- `merge` = **1 слот** (сериализованный `merge-train` в `main`).
- `ui` = **1 слот** (UI/скриншот-проверки одного инстанса приложения).
- `test` = **2 слота** (лёгкие C# юнит-тесты `Regram.Tests`).

### 2.3. Worktree и NTFS Junctions (`bin\worktree-init.ps1`)
Сборка `vcpkg_installed` и `Libraries\tdjson\x64-uwp` весит гигабайты и собирается >1 часа. Скрипт `.\bin\worktree-init.ps1`:
- Создаёт `.worktrees/w1..w3` в режиме `--detach`.
- Вешает **NTFS Junctions (`mklink /J`)** на корневые `vcpkg_installed`, `Libraries\tdjson\*-uwp` и `Libraries\wallet-engine`.
- Копирует gitignored `Telegram\Constants.Secret.cs`.
- Если задача меняет `Libraries/tdjson/regram.patch`, пересборка TDLib идёт отдельно в корневом слоте `heavy`.

### 2.4. Атомарная почта и 60с-наблюдатель
- **Связь между ролями:** Прораб и Комендант общаются JSON-файлами в `.pipeline/inbox/pending/` и `.pipeline/outbox/pending/`. Запись всегда идёт во временный файл с последующим `rename` (Move), разбор — перенос в `done/`.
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
