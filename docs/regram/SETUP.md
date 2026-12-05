# Установка среды и сборка Regram (изолированно на Windows 11)

Все переносимые утилиты, конфиги и кеши расположены внутри `D:\dev\regram-workspace\` и **не прописываются в системный `PATH` или реестр**.

## Структура workspace

```text
D:\dev\regram-workspace\
├── _tools\
│   ├── cmake\            # CMake 4.5.1 (>= 4.4, нужен для VS 18 и TDLib)
│   ├── php\              # PHP 8.5 NTS x64 (кодогенерация TDLib)
│   ├── pwsh\             # PowerShell 7.7 (скрипты и .claude/hooks)
│   ├── rustup\           # Изолированный RUSTUP_HOME
│   ├── cargo\            # Изолированный CARGO_HOME (Rust 1.100.1 для nova-safe)
│   ├── env.ps1           # Активатор PATH/env только для текущей сессии
│   └── install-vs.ps1    # Минимальная установка Visual Studio 2026 Community в _tools\vs
└── regram\               # Основной checkout (origin=oviron/regram, upstream=TelegramMessenger/Unigram)
```

---

## Шаг 1. Установка Visual Studio 2026 (единственный шаг с UAC)

Для сборки `Telegram.Modern.slnx` (.NET 10/11 + C++ TDLib + Clang `libyuv` + UWP) требуется **Visual Studio 2026 (v18)** с набором компонентов из `.vsconfig`. `Bootstrap.ps1` проверяет workload-идентификаторы IDE (`ManagedDesktop`, `NativeDesktop`, `Universal`), поэтому скрипт ставит **Visual Studio 2026 Community** с минимальным набором компонентов изолированно в `D:\dev\regram-workspace\_tools\vs`:

1. Откройте PowerShell **от имени администратора**.
2. Выполните:
   ```powershell
   powershell -ExecutionPolicy Bypass -File D:\dev\regram-workspace\_tools\install-vs.ps1
   ```

---

## Шаг 2. Ключи Telegram API (`Constants.Secret.cs`)

1. Скопируйте шаблон `Telegram\Constants.Secret.cs.template` в `Telegram\Constants.Secret.cs`:
   ```powershell
   Copy-Item D:\dev\regram-workspace\regram\Telegram\Constants.Secret.cs.template D:\dev\regram-workspace\regram\Telegram\Constants.Secret.cs
   ```
2. Подставьте ваши `ApiId` и `ApiHash` (те же, что использовались в macOS Taugram). Файл `Telegram\Constants.Secret.cs` находится в `.gitignore` и никогда не коммитится.

---

## Шаг 3. Первичная сборка зависимостей (`Bootstrap.ps1`)

Займёт ~1 час в первый раз (собирает TDLib + `vcpkg` порты + `wallet-engine`; при повторных запусках пересобирает только изменившееся):

```powershell
cd D:\dev\regram-workspace\regram
. D:\dev\regram-workspace\_tools\env.ps1
.\bin\slot.ps1 heavy -- powershell -ExecutionPolicy Bypass -File .\Bootstrap.ps1 -Arch x64 -Target uwp
```

> Передаём `-Target uwp`, так как основной таргет Regram — `Telegram.Modern.slnx` (это экономит 2+ часа на сборке форка WinUI XAML).

---

## Шаг 4. Сборка приложения и инициализация worktree

### Быстрая Debug-сборка (CoreCLR)
```powershell
. D:\dev\regram-workspace\_tools\env.ps1 -Quiet
.\bin\build.ps1
```
*(Скрипт занимает слот `build`, при первом запуске предварительно собирает `Libraries\nova-safe` с desktop CRT и затем последовательно собирает нативные проекты и `Telegram_Modern`.)*

### Release MSIX-бандл (ставится рядом с официальным Unigram)
```powershell
. D:\dev\regram-workspace\_tools\env.ps1 -Quiet
.\bin\slot.ps1 heavy -- pwsh -File .\Build.Modern.ps1 -Platform x64 -Identity Alternative
```

### Инициализация рабочих слотов (`.worktrees/w1..w3`)
После того как отработал `Bootstrap.ps1`, создайте 3 воркер-слота с NTFS junctions на `vcpkg_installed` и `Libraries\tdjson\x64-uwp`:
```powershell
.\bin\worktree-init.ps1 -Slots 3
```

---

## Шаг 5. Обновление от апстрима (`TelegramMessenger/Unigram`)

```powershell
git fetch upstream develop
git checkout main
git merge upstream/develop
# Если есть Libraries/tdjson/regram.patch — перепроверить наложение через Bootstrap.ps1
```
