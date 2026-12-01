# 190x4 Arsenal

Установщик программ 190x4 на свежую Windows: одно окно со списком, галочки, кнопка «Установить».

Скачать: https://direct.190x4.pw/arsenal/190x4-Arsenal.exe

![190x4 Arsenal](docs/screenshot.png)

## Что ставит

| Программа | Как ставится | Откуда |
|---|---|---|
| Steam | без окон, `/S` | зеркало, официальный сайт |
| Discord | без окон, ждёт первого обновления Discord | зеркало, официальный сайт |
| Ninety | без окон, `/S` | зеркало, GitHub |
| 190x4 Desktop | без окон, `/S` | зеркало обновлений Desktop |
| TG 190x4 Edition | без окон, `/VERYSILENT` | зеркало, GitHub |
| 190x4 Discord Kit | своё окно, нужен Discord | зеркало, GitHub |
| 190x4 Bloodmoon | своё окно, нужен Steam | зеркало обновлений Bloodmoon, GitHub |
| PC Control | своё окно, спрашивает Telegram ID | зеркало, GitHub |

Порядок установки совпадает с порядком в списке: сначала всё без окон, потом программы со своими окнами.

## Как устроено

- `app/` — программа на .NET Framework 4.8 (есть в Windows 10 и 11), WinForms, окно нарисовано вручную.
- `server/` — сборщик каталога на сервере 190x4. Таймер `190x4-arsenal-catalog.timer` раз в 10 минут читает `server/apps.json`, берёт последние релизы с GitHub и зеркала Desktop и Bloodmoon, скачивает новые установщики в `/var/www/html/arsenal/files/` и пишет `catalog.json`.
- Каталог: `https://direct.190x4.pw/arsenal/catalog.json`, копия в релизе `catalog` этого репозитория.
- Программа берёт каталог с сервера, при недоступности — с GitHub. Каждый установщик качает сначала с зеркала, потом с запасной ссылки.
- Проверка перед запуском: SHA-256 из каталога для программ 190x4, подпись Authenticode и имя издателя для Steam и Discord.
- Установленные программы определяются по записи в «Установленных приложениях» (`DisplayName`) или по файлу.
- Журнал: `%TEMP%\190x4-Arsenal\arsenal.log`.

Новая программа в списке — запись в `server/apps.json` и иконка 96×96 в `server/icons/`, затем `server/install.sh` на сервере. Пересобирать программу не нужно.

## Сборка и выпуск

На VPS не собираем. Тег `vX.Y.Z` запускает `.github/workflows/build.yml`: сборка на `windows-latest` и релиз с `190x4-Arsenal.exe`. Сервер в течение 10 минут кладёт его по постоянной ссылке выше.

Иконки собирает `tools/make-icons.py` из соседних проектов 190x4.

## Сервер

```bash
server/install.sh
```

Блок nginx для `direct.190x4.pw` — `server/nginx-direct.conf`.
