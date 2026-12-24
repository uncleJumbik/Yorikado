# Проверка изоляции `--demo`

Нужны Windows x64, интерактивный рабочий стол, Windows PowerShell 5.1 и .NET 10 SDK. Запускайте команды из корня проекта. Для локального SDK в `.dotnet` укажите в текущем окне PowerShell `$env:DOTNET_ROOT = (Resolve-Path .\.dotnet).Path` и используйте `& .\.dotnet\dotnet.exe` вместо `dotnet`.

## Сборка и тестирование

```powershell
$ErrorActionPreference = 'Stop'
dotnet build Yorikado.slnx -c Release
if ($LASTEXITCODE) { throw 'Build failed' }
dotnet run --no-build --project tests/Yorikado.Tests -c Release
if ($LASTEXITCODE) { throw 'Session tests failed' }

$work = Join-Path $PWD ('artifacts\check-' + [guid]::NewGuid().ToString('N'))
$build = Join-Path $work 'Yorikado-win-x64'
dotnet publish src/Yorikado -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false -p:DebugType=None -o $build
if ($LASTEXITCODE) { throw 'Publish failed' }
Copy-Item -LiteralPath 'LICENSE','src/Yorikado/Assets/START.txt' -Destination $build
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = "$build.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($build, $zip)
$pkg = Join-Path $work 'unpacked'
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $pkg)
Get-FileHash -LiteralPath $zip -Algorithm SHA256

$exe = Join-Path $pkg 'Yorikado.exe'
foreach ($lang in 'ru-RU','en-US') {
    $app = Start-Process -FilePath $exe -ArgumentList "--demo --smoke-test --locale $lang" -WorkingDirectory $work -WindowStyle Hidden -Wait -PassThru
    if ($app.ExitCode -ne 0) { throw "WPF smoke test failed for $lang" }
}
$stub = 'tests\Yorikado.LaunchStub\bin\Release\net10.0-windows\Yorikado.LaunchStub.exe'
powershell.exe -STA -File .\tools\Test-DemoEntry.ps1 -PackageDirectory $pkg -StubPath $stub
if ($LASTEXITCODE) { throw 'Packaged entry test failed' }
```

Для проверки готового ZIP распакуйте его и задайте `$pkg` равным папке с `Yorikado.exe`. После сборки решения выполните блок с `$stub` и `Test-DemoEntry.ps1`. Для команды `--smoke-test` нужен отдельный существующий рабочий каталог `$work`.

## Что проверяет тест

[Скрипт](../tools/Test-DemoEntry.ps1) использует отдельную копию чистого пакета в `artifacts/demo entry <id>/`. Он проверяет архитектуру EXE, создаёт собственные `overrides` с другим названием игры и постером и связывает ярлыки с [заглушкой](../tests/Yorikado.LaunchStub/Program.cs). Заглушка пишет по одной строке в `Launch probe/launches.txt` и завершается. Используйте только собранную из этого проекта заглушку. Она запускается в обычном режиме и требует .NET 10. Для переносимого клиента среда выполнения включена в пакет.

| Запуск EXE | Ожидаемый результат |
| --- | --- |
| `--demo --visual-test --screen 11` с экспортом | Хеш PNG совпадает до и после добавления локального каталога и `art/breach-wide.png`. |
| `--windowed` | В каталоге видно `Local override marker`. Игра и ярлык Discord добавляют по одной записи в журнал заглушки. |
| `--demo --windowed` | Показано встроенное название Breach 07 и два уведомления об имитации. При тех же путях к EXE новых записей нет. |

Оба интерактивных прохода используют UI Automation в окне запущенного тестом процесса. Проверяются код `070707`, уменьшение времени, подтверждение выхода и возврат на экран входа. Состав и SHA-256 файлов в `overrides` сверяются после каждого прохода. Время истечения сеанса проверяет отдельный тест с управляемыми часами в [Yorikado.Tests](../tests/Yorikado.Tests/Program.cs).

Команда `--smoke-test` всегда использует имитацию. Доказательством работы обычного запуска служат две записи от заглушки в интерактивном тесте. Для обоих режимов скрипт печатает путь к тестовой папке и результаты.
