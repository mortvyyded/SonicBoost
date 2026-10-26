<!-- SUPPORT-START -->
<p align="center">
  <b>💛 Поддержать проект</b> · <b>USDT</b> (Tether) в сети <b>TRC20</b>:<br/>
  <code>TEHHyPSeZ7t5vfVJmjtEBkqJdpfcrm1wqg</code>
</p>
<!-- SUPPORT-END -->

<!-- ROSEVPN-BANNER-START -->
<p align="center">
  <a href="https://t.me/rosevpnru_bot">
    <img alt="RoseVPN — быстрый VPN" src="https://img.shields.io/badge/%F0%9F%8C%B9%20RoseVPN-%D0%9F%D0%BE%D0%B4%D0%BA%D0%BB%D1%8E%D1%87%D0%B8%D1%82%D1%8C%D1%81%D1%8F%20%D0%B2%20Telegram-E63946?style=for-the-badge&logo=telegram&logoColor=white&labelColor=1a1a1a" height="40"/>
  </a>
</p>
<p align="center">
  <sub><b>Быстрый VPN с обходом YouTube, Discord, Instagram</b> · Бесплатный пробный период · Подключение за 30 секунд через бот <a href="https://t.me/rosevpnru_bot">@rosevpnru_bot</a></sub>
</p>

---

<!-- ROSEVPN-BANNER-END -->

<div align="center">

# SonicBoost

### Оптимизация Windows для игр в один клик

[![Build](https://github.com/by-sonic/SonicBoost/actions/workflows/build-release.yml/badge.svg)](https://github.com/by-sonic/SonicBoost/actions)
[![Release](https://img.shields.io/github/v/release/by-sonic/SonicBoost?color=1e90ff&label=Скачать)](https://github.com/by-sonic/SonicBoost/releases/latest)
[![License](https://img.shields.io/github/license/by-sonic/SonicBoost?color=00d4aa)](LICENSE)
[![Stars](https://img.shields.io/github/stars/by-sonic/SonicBoost?style=social)](https://github.com/by-sonic/SonicBoost)

**SonicBoost** — бесплатная утилита с открытым исходным кодом для тонкой настройки Windows 10/11 под игры.  
28+ твиков реестра, управление службами, очистка телеметрии, оптимизация сети — всё с красивым UI и обратной связью.

[Скачать .exe](https://github.com/by-sonic/SonicBoost/releases/latest) · [Статья на Хабре](#) · [RoseVPN](https://t.me/rosevpnru_bot)

</div>

---

## Возможности

| Модуль | Описание |
|--------|----------|
| **Игровые твики** | 28 оптимизаций реестра: Game Bar, Game DVR, HAGS, приоритеты GPU/CPU, таймеры, фоновые приложения |
| **Управление службами** | Отключение 18 ненужных служб (телеметрия, Xbox, факс, геолокация) с цветовыми статусами |
| **Конфиденциальность** | Блокировка телеметрии Microsoft, рекламного ID, Copilot, Recall, журнала активности |
| **Очистка системы** | Удаление 25+ предустановленных приложений (Cortana, Teams, Candy Crush...) + очистка temp |
| **Оптимизация сети** | Отключение Nagle, TCP-оптимизация, настройка DNS (Cloudflare/Google/Quad9) |
| **Драйверы** | Определение оборудования и ссылки на последние драйверы |
| **Электропитание** | Ultimate Performance, отключение гибернации, управление планами питания |
| **Откат** | Исходное значение каждого параметра сохраняется на диск. Откат одной кнопкой + экспорт `.reg` и `.bat` для восстановления вручную |

## Скриншоты

> Тёмный интерфейс на базе WPF UI (Fluent Design) с Mica-эффектом

## Быстрый старт

### Скачать готовый EXE

1. Перейди в [Releases](https://github.com/by-sonic/SonicBoost/releases/latest)
2. Скачай `SonicBoost.exe`
3. Запусти **от имени администратора**
4. Переключай твики — каждый сразу записывается в реестр, статус перечитывается оттуда же
5. Не понравилось — раздел **«Откат»** возвращает всё к состоянию до SonicBoost

> ### ⚠️ Внимание пользователям v1.1.0
>
> В сборке **v1.1.0 переключатели твиков ничего не применяли**: клик менял только
> подпись в интерфейсе, в реестр не писалось ничего, и после перезапуска всё
> «откатывалось». Работала только кнопка «Применить все» — причём она пропускала
> те твики, которые вы перед этим потыкали. Восстановительных файлов приложение
> тоже не создавало. Всё это исправлено; обновитесь до последнего релиза.

### Собрать из исходников

```bash
git clone https://github.com/by-sonic/SonicBoost.git
cd SonicBoost
dotnet publish src/SonicBoost/SonicBoost.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

Готовый файл: `publish/SonicBoost.exe`

## Технологии

- **.NET 8** — WPF, self-contained single-file
- **WPF UI (Fluent)** — Mica, тёмная тема, Fluent Design
- **CommunityToolkit.Mvvm** — MVVM, source generators
- **Реестр Windows** — прямое чтение/запись через `Microsoft.Win32`

## Безопасность и откат

- Перед первой записью в параметр его исходное значение сохраняется в
  `%LocalAppData%\SonicBoost\Backups\state.json` — **на диск, а не в память**,
  поэтому откат доступен и после перезапуска приложения
- Раздел **«Откат»**: вернуть всё одной кнопкой, посмотреть число изменений,
  выгрузить `.reg` (реестр) и `.bat` (типы запуска служб) для ручного
  восстановления — даже без SonicBoost
- Служба при включении обратно получает **свой исходный** тип запуска, а не
  «Вручную» по умолчанию
- Правки файла `hosts` помечены маркерами и снимаются кнопкой «Снять блокировку»
- Массовые операции («Применить все», «Отключить все безопасные») спрашивают
  подтверждение и показывают, сколько и чего именно изменится
- Цветовая маркировка рисков: **Безопасно** / **Умеренно** / **Продвинуто**
- Открытый исходный код — проверяй каждую строку

## RoseVPN

Защита соединения + низкий пинг для игр.  
Подключение через Telegram-бота: [@rosevpnru_bot](https://t.me/rosevpnru_bot)

## Лицензия

MIT — используй свободно. Звёздочка на репозитории приветствуется.

---

<div align="center">
  <b>Сделано с любовью к играм</b><br>
  <a href="https://t.me/rosevpnru_bot">RoseVPN</a> · <a href="https://github.com/by-sonic/SonicBoost">GitHub</a>
</div>
