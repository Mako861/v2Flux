# Выпуск v2Flux: коммит и публикация

Инструкция только для того, что делаете вы. Подготовка release note, тесты и
сборка – в [AGENT.md](AGENT.md).

## Переход на 0.1.0

В `v2rayN/Directory.Build.props` поле `Version` задаёт версию интерфейса, updater и ZIP.
`CoreVersion` и `CoreRevision` фиксируют базу v2RayN.

1. Для старых клиентов один раз используйте тег `v8.0.5.14` на коммите 0.1.0.
   Сборка из чистого тега – `python3 scripts/release/build.py --require-tag --expect-tag v8.0.5.14`.
   В манифесте тег совпадает с GitHub, приложение уже сообщает 0.1.0.
2. Оставьте переходный выпуск последним стабильным на время миграции.
   Проверьте обновление с 8.0.5.13 на Windows. Клиент 0.1.0 игнорирует четырёхчастные теги.
3. Следующий стабильный выпуск использует обычный тег `v0.1.1`.
   Пропустившим переходный выпуск потребуется вручную установить новый ZIP,
   поскольку старый клиент сравнивает номер последнего стабильного тега с 8.x.

**Git – на Windows:** коммит, тег и push делаете вы. Контейнер или агент
тестирует и собирает ZIP. Публикация также выполняется с Windows.

## Тестовый пакет Windows x64

Для обычной тестовой сборки запускается `python scripts/release/build.py --test`.
Готовый ZIP и сопутствующие файлы всегда записываются в `artifacts/release/test-win-x64/`.
Предыдущий комплект заменяется после успешной сборки и проверки нового ZIP.
Версионные папки предназначены для самостоятельных релизных комплектов.

## Сценарий «давай сделаем релиз»

1. Агент сравнивает прошлый релиз с текущим деревом, прогоняет сборку и
   тесты (`v2Flux.slnx`, `scripts/release`, `ServiceLib.Tests`, `V2Flux.Tests`,
   `V2Flux.UiTests`), разбивает изменения на логические локальные коммиты по
   группам (инфраструктура/сборка, безопасность, ядро/рантайм, дизайн/UI, тесты,
   документация), поднимает версию в `Directory.Build.props`, делает финальный
   коммит `release: v2Flux X.Y.Z` и ставит локальный аннотированный тег `vX.Y.Z`.
2. Вы проверяете `git log`, `HEAD` и тег и отправляете ветку `master` и тег
   `vX.Y.Z` в GitHub (`git push`).
3. После `push` агент собирает чистый комплект из тега
   (`artifacts/release/<тег>/`: четыре ZIP для Windows/Linux, `SHA256SUMS.txt`,
   `release-manifest.json`, `publish.py` и `RELEASE_NOTES.md`) и проверяет его
   через `publish.py --dry-run`. Команды – в [AGENT.md](AGENT.md).
4. Вы публикуете релиз (`publish.py --publish` и обязательно
   `--verify-release`, ниже). GitHub Actions (`release-macos.yml`) после
   публикации автоматически собирает и прикрепляет macOS `.dmg`, `.zip` и
   `SHA256SUMS-macos.txt`.

### Формат release note

Release note готовит агент. При проверке достаточно убедиться, что он
начинается с одной таблицы скачивания (`Платформа / Platform` | `Скачать / Download`) со ссылками `Download v2Flux for …`, а после неё идут
патч-ноты, ограничения и шаги обновления. Полные правила и шаблон – в
[AGENT.md](AGENT.md#формат-release-note).

## Коммит, тег и push

Откройте PowerShell 7 в общей папке Git-репозитория `v2Flux`.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

Set-Location -LiteralPath (git rev-parse --show-toplevel)
git --no-pager status --short --branch --untracked-files=all
```

Проверьте список изменений: в нём не должно быть чужих правок, локальных
данных и учётных данных.

### Если коммит ещё не сделан

```powershell
$props   = [xml](Get-Content -Raw -LiteralPath 'v2rayN/Directory.Build.props')
$version = [string]$props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^\d+(\.\d+){2}$') {
    throw "Нужна трёхчастная версия, сейчас: '$version'"
}

$tag = "v$version"
if (git tag --list $tag) {
    throw "Тег $tag уже существует: поднимите версию."
}

git add -A
git --no-pager diff --cached --stat
git --no-pager diff --cached --check
git commit -m "release: v2Flux $version"
git submodule update --init --recursive
if (git status --porcelain) {
    throw 'После коммита остались правки: тег не ставим.'
}
git tag -a $tag -m "v2Flux $version"

git push origin master
git push origin $tag

git --no-pager log -1 --oneline
git rev-parse --short HEAD
git rev-parse --short "$tag^{}"
```

Две последние строки должны совпасть: тег стоит на текущем коммите.

### Если агент уже сделал коммит и тег

Проверьте, что тег указывает на текущий коммит, и отправьте ветку с тегом:

```powershell
$props   = [xml](Get-Content -Raw -LiteralPath 'v2rayN/Directory.Build.props')
$version = [string]$props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$tag     = "v$version"

git --no-pager status --short --branch --untracked-files=all
git --no-pager log -1 --oneline
git rev-parse --short HEAD
git rev-parse --short "$tag^{}"

git push origin master
git push origin $tag
```

Если две строки с `rev-parse` не совпали, тег стоит не на том коммите: не
отправляйте его, а разберитесь с коммитом. Если итоговый коммит изменился,
нужна новая сборка под тем же тегом.

## Публикация и проверка

Готовый комплект лежит в `v2Flux/artifacts/release/<тег>/`. Откройте
PowerShell 7 в папке готового выпуска (например, `v0.1.0`).

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$dist = (Get-Location).Path
$tag  = Split-Path -Leaf $dist
if ($tag -notmatch '^(v\d+(\.\d+){2}|v8\.0\.5\.14)$') {
    throw "Откройте PowerShell в папке выпуска вида v0.1.0, а не в: $dist"
}

python .\publish.py --dist $dist --expect-tag $tag --dry-run
```

Для доступа к GitHub выберите один вариант:

- **GitHub CLI:** установите `gh` и выполните `gh auth login`. Если `gh`
  установлен, но не найден в PATH, задайте `$env:GH_PATH`.
- **Токен:** создайте fine-grained токен с разрешением Contents: read/write и
  задайте его только в текущем сеансе PowerShell:

  ```powershell
  $env:GH_TOKEN = "…"
  ```

Тег уже должен быть отправлен в GitHub (раздел выше). `--dry-run` проверяет
комплект локально и не обращается к GitHub.

Опубликуйте и проверьте:

```powershell
$PublishArgs = @(
    '.\publish.py'
    '--dist'
    $dist
    '--expect-tag'
    $tag
)

python @PublishArgs --publish
python @PublishArgs --verify-release
```

`--publish` загружает файлы в черновик, проверяет ассеты и только затем
публикует релиз как latest. Если релиз уже опубликован, команда остановится –
выполните только `--verify-release`. При найденных расхождениях:

```powershell
python @PublishArgs --repair
python @PublishArgs --verify-release
```

Если публикация прервалась и остался черновик, повторите `--publish`. Не
делайте force-push: если коммит изменился, соберите новый комплект под новым
тегом. После публикации проверьте, что релиз содержит все четыре ZIP,
`SHA256SUMS.txt` и `release-manifest.json`, и по возможности проверьте
обновление с предыдущей версии.

## Обновление кода без выпуска

```powershell
git add -A
git commit -m "fix: краткое описание"
git push origin master
```

Версия и тег не меняются, релиз не создаётся. Сам по себе push ничего не
публикует.

Всё остальное – подготовка release note, тесты, сборка до коммита и из тега,
экспериментальные сборки – в [AGENT.md](AGENT.md).
