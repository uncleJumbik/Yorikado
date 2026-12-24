<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/wordmark-dark.svg">
    <img src="docs/wordmark.svg" width="284" alt="Yorikado">
  </picture>
</p>
<p align="center"><strong>Игровая оболочка и стойка администратора для компьютерных клубов.</strong><br>
Попробуйте обе роли на одном компьютере с Windows.</p>

<p align="center">
  <a href="https://github.com/uncleJumbik/Yorikado/releases/download/v0.6.7-preview.1/Yorikado-0.6.7-preview.1-win-x64.zip"><strong>Скачать для Windows</strong></a> &nbsp;·&nbsp;
  <a href="https://github.com/uncleJumbik/Yorikado/releases/download/v0.6.7-preview.1/Yorikado-Preview.mp4">Видео · 20 с</a> &nbsp;·&nbsp;
  <a href="#за-стойкой">Стойка</a> &nbsp;·&nbsp;
  <a href="#свой-каталог">Свой каталог</a> &nbsp;·&nbsp;
  <a href="docs/roadmap.ru.md">План разработки</a> &nbsp;·&nbsp;
  <a href="README.md">English</a>
</p>

[![ПК 07. На главной постер Kirisame, шесть недавних игр, часы и баланс гостя](docs/screens/guest-home-ru.png)](docs/screens/guest-home-ru.png)

<p align="center"><strong>Preview 1</strong> &nbsp; / &nbsp; Windows x64 &nbsp; / &nbsp; WPF + .NET 10 &nbsp; / &nbsp; Русский и английский</p>

## Демо

1. Скачайте [ZIP для Windows x64](https://github.com/uncleJumbik/Yorikado/releases/download/v0.6.7-preview.1/Yorikado-0.6.7-preview.1-win-x64.zip) (128 МБ). Распакуйте архив целиком в новую папку.
2. Откройте **`Yorikado Demo.exe`**. Вы сразу окажетесь на главной **ПК 07**.

Для демо хватит файлов из архива. Интернет, сервер и установленные игры не нужны. При нажатии на игру или приложение вы увидите имитацию запуска. Закройте окно, чтобы сбросить данные.

Чтобы попробовать вход самостоятельно, завершите сеанс, выберите **«По коду»** и введите **`070707`**. Под формой входа можно переключить язык.

[Описание выпуска и контрольные суммы](https://github.com/uncleJumbik/Yorikado/releases/tag/v0.6.7-preview.1)

**Запуск из исходников** требует Windows и [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Откройте PowerShell в корне проекта и выполните

```powershell
dotnet run --project src/Yorikado -c Release -- --demo --windowed --quick-start --locale ru-RU
```

## На месте гостя

| Выберите игру | Сделайте заказ |
| :--- | :--- |
| [![Библиотека с обложками и фильтрами](docs/screens/guest-library-ru.png)](docs/screens/guest-library-ru.png) | [![В корзине кола и чизбургер](docs/screens/guest-bar-ru.png)](docs/screens/guest-bar-ru.png) |
| Нажмите **Ctrl+F**, введите **Breach** и нажмите **Enter**. Сердечко на обложке добавит игру в избранное. | Закажите колу и чизбургер за 370 ₽. Затем добавьте час за 180 ₽. Из начальных 850 ₽ на счёте останется **300 ₽**. |

<details>
<summary><strong>Ещё четыре экрана и горячие клавиши</strong></summary>

| Вход | Профиль гостя |
| --- | --- |
| [![Форма входа](docs/screens/login-ru.png)](docs/screens/login-ru.png) | [![Профиль и выбор обложки](docs/screens/guest-profile-ru.png)](docs/screens/guest-profile-ru.png) |
| **Настройки ПК** | **Продление сеанса** |
| [![Настройки экрана](docs/screens/guest-settings-ru.png)](docs/screens/guest-settings-ru.png) | [![Предложения по продлению](docs/screens/guest-extend-ru.png)](docs/screens/guest-extend-ru.png) |

**F11** переключает полноэкранный режим. **Esc** возвращает назад. **Alt+F4** закрывает окно. Анимации можно отключить в разделе **Настройки ПК → Интерфейс**.

</details>

## За стойкой

По [инструкции для двух мест](docs/DESK.txt) откройте стойку в браузере и два гостевых окна. Выдайте полчаса на **07** и час на **08**. Продлите только второй сеанс на 30 минут. Проверьте, что срок на первом ПК остался прежним.

| Станция 08 после продления | Итог смены при двух активных сеансах |
| --- | --- |
| [![Стойка с историей визита 08](docs/screens/desk-08-active.png)](docs/screens/desk-08-active.png) | [![Отчёт по местам 07 и 08](docs/screens/desk-shift-closed.png)](docs/screens/desk-shift-closed.png) |

Закройте смену. При начальном тарифе получится **3 операции · 120 минут · 360 ₽**. Время у обоих гостей продолжит идти. После перезапуска сервера окна подключатся снова с прежними сроками.

> **Границы Preview**  
> Все окна работают на одном компьютере. Суммы расчётные, заказы в баре имитируются. Оплаты, блокировки Windows и подключения по сети клуба пока нет. В сеансе со стойкой доступны только [локально разрешённые приложения](docs/applications.md). Изначально список пуст.

[Пять мест на одном ПК](docs/rehearsal.md) · [Тарифы](docs/pricing.md) · [Отчёт смены](docs/shifts.md) · [Копия и восстановление](docs/backup.md)

## Свой каталог

Начните с замены главного постера. В распакованном комплекте скопируйте `Client/Assets/catalog.json` в `Client/overrides/catalog.json`. Оставьте идентификаторы игр и положите свою панораму в `Client/overrides/art/hero.png`. Откройте `Client/Yorikado.exe` напрямую. Демо из корня всегда показывает встроенную графику.

[Размеры изображений и источники](docs/assets.md) · [Каталог и переводы](src/Yorikado/Assets) · [Логика сеанса](src/Yorikado.Core) · [Сервер](src/Yorikado.Server)

## Участие в разработке

Для первого вклада подойдёт снимок обрезанной надписи с указанием масштаба Windows, правка перевода или тест для таймера. Писать можно на русском и английском.

[Как внести изменения](CONTRIBUTING.md) · [Как сообщить об уязвимости](SECURITY.md) · [Что вошло в Preview](CHANGELOG.md)

Для кода в проекте действует [лицензия MIT](LICENSE). Условия использования Manrope и .NET и сведения об иллюстрациях приведены в [перечне компонентов](docs/THIRD-PARTY.txt).
