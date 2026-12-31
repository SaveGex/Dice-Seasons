# Dice Seasons

Мод на пори року для гри **Dice Kingdoms**: весна, літо, осінь і зима змінюють вигляд островів і врожай їжі.

![Острів Європи: весна, літо, три ходи осені, зима](docs/europe.jpg)

## Що додає

- **Пори року.** Кожна триває 3 ходи: весна → літо → осінь → зима → знову весна. Сезон і скільки ходів лишилось видно під лічильником ходів.
- **Їжа.** Будівлі, що дають їжу, приносять улітку +25%, восени +50%, а взимку −50%. Рибальські човни взимку ловлять як завжди, бо море не замерзає. Острови зі снігом (вікінги) звиклі до холоду: взимку в них без втрат, зате влітку без бонусу, а восени лише +25%. За рік виходить стільки ж, скільки в інших. Числа однакові в усіх гравців, бо залежать лише від номера ходу й раси.
- **Листяні дерева.** Замість ігрових дерев ростуть згенеровані дуби, і кожен трохи інший. Навесні вони брунькуються (частина цвіте рожевим і білим), улітку темнішають, восени жовтіють, червоніють і рідшають, а взимку стоять голі із засніженими гілками. У пустелі й джунглях ростуть пальми, у вікінгів лишаються їхні ялинки.
- **Листопад.** Листя падає саме з крон: кружляє, гойдається, як справжній листок, його підхоплюють пориви вітру. На землі воно лежить купками, а на воді пливе й тоне. Вітер щоразу інший: напрям і сила плавно змінюються, а пориви проходять по карті хвилями.
- **Сніг.** Взимку острови засніжені, сніг то ледь пролітає, то переходить у хуртовину.
- **Мишка.** Проведіть курсором крізь дерева: вони гойдаються й скидають листя, пелюстки або сніг. Опале листя розлітається з-під курсора.
- **Вікінги.** Їхній сніговий острів навесні відтає, улітку зеленіє тундрою, восени буріє, а взимку знову білий.

![Острів вікінгів протягом року](docs/vikings.jpg)

![Пальми влітку, восени і взимку](docs/palms.jpg)

## Встановлення

Потрібні Dice Kingdoms v1.0.4, BepInEx 6 (IL2CPP, перевірено з be.791) і мод ModCore 1.3.1.

1. Встановіть BepInEx і ModCore.
2. Покладіть [`release/DiceSeasons.dll`](release/DiceSeasons.dll) у `BepInEx/plugins`.
3. Запустіть гру.

Під Linux (Proton) BepInEx запрацює лише з `winhttp` як native,builtin, наприклад `WINEDLLOVERRIDES="winhttp=n,b" %command%` у параметрах запуску Steam.

У спільній грі мод однакової версії потрібен **усім гравцям**, бо він змінює врожай.

## Налаштування

`BepInEx/config/dicekingdoms.seasons.cfg`:

| Параметр | Що робить |
|---|---|
| `WeatherParticles` | Сніг, листя й пелюстки, що падають. Вимкніть для простішої графіки, у матчі це **F6** |
| `SeasonalTrees` | Згенеровані дуби й пальми замість ігрових дерев |
| `MouseInTrees` | Дерева реагують на курсор |
| `ThawSnowIslands` | Острови вікінгів відтають улітку |
| `AutoUpdate` | Самооновлення з цього репозиторію |

**F8** показує вигляд наступної пори року (лише вигляд, врожай не змінюється). Кольори, сонце й сніг кожної пори можна підкрутити в `BepInEx/config/dicekingdoms.seasons.looks.json`: мод перечитує його просто під час гри.

## Оновлення

Під час запуску мод перевіряє, чи є тут новіша версія, сам завантажує її та просить перезапустити гру. Файл приймається лише зі збігом контрольної суми з [`release/version.json`](release/version.json). Вимкнути: `AutoUpdate = false`. Копії з менеджера модів оновлює сам менеджер.

## Збирання

```
dotnet build src -c Release -o out
```

Шлях до гри береться з `GameDir` (за замовчуванням стандартна тека Steam), його можна задати так: `-p:GameDir=...`.

---

**English.** Seasons for Dice Kingdoms. Every season lasts 3 turns. Food: summer +25%, autumn +50%, winter −50% (fishing boats are spared; snow islands lose nothing in winter but gain less in summer and autumn). Generated oaks blossom, turn yellow and red, shed their leaves and stand bare in winter; palms grow in deserts and jungles; the Vikings keep their firs and their snow thaws to tundra in summer. Leaves fall from the crowns with their own physics, wind gusts sweep across the map, snowfall drifts between flurries and blizzards, and the mouse shakes trees and scatters fallen leaves. Needs BepInEx 6 IL2CPP and ModCore 1.3.1. Every player in a match needs the same version. F6 toggles the falling particles, F8 previews the next season's looks.
