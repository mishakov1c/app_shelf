# Static source audit: fail if new Russian UI strings lack an English counterpart.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
# Canonical cached weather descriptions, parsing keywords, legacy window-size keys,
# imported defaults and the language names are data/identifiers, not untranslated UI.
$allowed = @{
    'AppShelf.cs' = @(
        '"н/д"',
        '"ясно"',
        '"малооблачно"',
        '"пасмурно"',
        '"туман"',
        '"морось"',
        '"дождь"',
        '"снег"',
        '"гроза"',
        '"переменная погода"',
        '"мокрый снег"',
        '"переменная облачность"',
        '"облачно"',
        '"Диапазоны — по точкам прогноза за местный день города, не измеренные суточные экстремумы."',
        '"кемерово"',
        '"кемерово, россия"',
        '"Кемерово"',
        '"Русский"',
        '"Язык / Language"'
    )
    'WeatherProviders.cs' = @(
        '"н/д"',
        '"гроза"',
        '"снег"',
        '"мокрый снег"',
        '"дождь"',
        '"туман"',
        '"ясно"',
        '"переменная облачность"',
        '"облачно"',
        '"переменная погода"',
        '"Диапазоны — по точкам прогноза за местный день города, не измеренные суточные экстремумы."'
    )
    'Collections.cs' = @(
        '"Выбрано"',
        '"каталог"',
        '"поиск"',
        '"войти"',
        '"корзина"',
        '"избранное"',
        '"доставка"',
        '"скидка"',
        '"оценка"',
        '"отзыв"',
        '"оплата"',
        '"бонус"',
        '"купить"',
        '"добавить"',
        '"покупателей"',
        '"продавец"',
        '"заказ"',
        '"выбрать"',
        '"рассрочка"',
        '"доступно"',
        '"баллы"',
        '"ozon карта"',
        '"Название:"',
        '"Наименование:"',
        '"Описание:"',
        '"Описание"',
        '"Описание товара"',
        '"характеристики"',
        '"отзывы"',
        '"вопросы"',
        '"похожие товары"',
        '"о товаре"',
        '@"^(?:бренд|производитель|brand)\s*[:—-]\s*(?<value>.+)$"',
        '@"^(?:артикул|код товара|sku)\s*(?:ozon)?\s*[:№#—-]\s*(?<value>[\w-]+)"'
    )
    'CollectionsWindow.cs' = @(
        '"ссыл"',
        '"товар"',
        '"цена"',
        '"стоимость"',
        '"бренд"',
        '"производитель"',
        '"артикул"'
    )
    'FluentUi.cs' = @(
        '"AppShelf — Поля — "',
        '"AppShelf — Поля подборки"',
        '"AppShelf — Обновления"',
        '"AppShelf — обновления"',
        '"AppShelf — Добавить сайт"',
        '"AppShelf — Адрес сайта"',
        '"AppShelf — О программе"',
        '"AppShelf — таймер"',
        '"AppShelf — Помодоро"',
        '"AppShelf — галерея фонов"',
        '"AppShelf — настройки"',
        '"AppShelf — Свой интервал"',
        '"AppShelf — Быстрые интервалы"',
        '"AppShelf — Напоминания"',
        '"AppShelf — Подтверждение"',
        '"AppShelf — Очистить историю"',
        '"AppShelf — Новая подборка"',
        '"AppShelf — Настройки подборки"',
        '"AppShelf — Поле подборки"',
        '"AppShelf — Импорт подборок"',
        '"AppShelf — Новая запись"',
        '"AppShelf — Изменить запись"',
        '"AppShelf — Обложка по ссылке"',
        '"AppShelf — Импорт из текста страницы"',
        '"AppShelf — резервные копии"',
        '"AppShelf — Извлечение программ"',
        '"AppShelf — Обновление плагина"',
        '"AppShelf — Команды плагина"',
        '"AppShelf — Добавить индикатор"',
        '"AppShelf — Добавить виджет"'
    )
}
$lexer = @'
(?s)//[^\r\n]*|/\*.*?\*/|@"(?:[^"]|"")*"|"(?:\\.|[^"\\\r\n])*"|'(?:\\.|[^'\\\r\n])*'
'@
$pairTail = '^\s*,\s*"(?<en>(?:\\.|[^"\\\r\n])+)"\s*\)'
$failures = New-Object 'System.Collections.Generic.List[string]'
$translated = 0
foreach ($file in @(Get-ChildItem -LiteralPath $root -Filter '*.cs' -File | Where-Object { $_.Name -ne 'VersionInfo.cs' })) {
    $source = [IO.File]::ReadAllText($file.FullName)
    foreach ($token in [regex]::Matches($source, $lexer)) {
        $literal = $token.Value
        if (-not ($literal.StartsWith('"') -or $literal.StartsWith('@"'))) { continue }
        if ($literal -notmatch '[\u0400-\u04ff]') { continue }
        $start = [Math]::Max(0, $token.Index - 70)
        $prefix = $source.Substring($start, $token.Index - $start)
        if ($prefix -match '(?:UiLanguage\.T|LocalizeText)\(\s*$') {
            $tail = $source.Substring($token.Index + $token.Length)
            $pair = [regex]::Match($tail, $pairTail)
            if ($pair.Success -and $pair.Groups['en'].Value -notmatch '[\u0400-\u04ff]' -and
                -not [string]::IsNullOrWhiteSpace($pair.Groups['en'].Value)) {
                $translated++
                continue
            }
        }
        if ($allowed.ContainsKey($file.Name) -and $allowed[$file.Name] -ccontains $literal) { continue }
        $line = 1 + [regex]::Matches($source.Substring(0,$token.Index), "\n").Count
        $failures.Add(('{0}:{1}: {2}' -f $file.Name,$line,$literal))
    }
}
if ($failures.Count -ne 0) {
    $failures | ForEach-Object { Write-Host $_ }
    throw "Unclassified Russian literals: $($failures.Count)"
}
if ($translated -lt 100) { throw "Expected localized source strings; found $translated" }
Write-Host "PASS localization audit: $translated RU/EN literal pairs; no unclassified Russian strings."
