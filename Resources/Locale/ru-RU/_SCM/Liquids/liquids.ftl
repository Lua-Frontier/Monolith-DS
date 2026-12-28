wg-liquids-beach = пляжный песок
wg-liquids-shallows = мелководье
wg-liquids-sea = открытая вода
wg-liquids-surface = Neris
# SCM-start
wg-liquids-beacon = Юго-восточный маяк
wg-liquids-pier-note = записка с причала
wg-liquids-pier-note-content =
    Спасательные жилеты в ящике. Если пропала связь, вернитесь по настилу на берег. С поляны идите на север к станции связи.

    Курсы от ящика на причале, по часовой стрелке от севера.
    Понтон "Крачка", { $pontoonBearing }°, { $pontoonRange } м. Там остался журнал погружений.
    Островное убежище, { $shelterBearing }°, { $shelterRange } м.
ent-SCMNerisCoastalFishing = рябь на мелководье
    .desc = Среди камней видны рыба и ракушки.
ent-SCMNerisPier = настил причала
    .desc = Прочный настил из стальных плит.
ent-SCMNerisPierPatched = залатанный настил причала
    .desc = По краям приваренной заплаты уже проступила ржавчина.
ent-SCMNerisPierStained = промасленный настил причала
    .desc = В решётке застрял густой мазут.
ent-SCMNerisPierLitter = замусоренный настил причала
    .desc = От старых накладных остались только мокрые клочки бумаги.
ent-SCMNerisPierEdge = край причала
    .desc = Жёлтые полосы отмечают границу настила.
ent-SCMNerisPierFender = край причала с кранцем
    .desc = Старая шина смягчает удары о причал при швартовке.
ent-SCMNerisMarker = береговой огонь
    .desc = Герметичный фонарь с автономным питанием.
ent-SCMNerisBeacon = островной маяк
    .desc = Холодный свет маяка виден с воды даже ночью.
ent-SCMNerisRescueCache = спасательный ящик
    .desc = Спасательные жилеты, фонарь и аптечка на случай нехватки кислорода.
# SCM-end
wg-liquids-seabed = дно океана Neris
wg-liquids-climate = Тёплые пресноводные моря
wg-liquids-hazard = Большая глубина и сильные течения
wg-liquids-dive = Нырнуть ко дну
wg-liquids-surface-verb = Всплыть
wg-liquids-blocked = Здесь не проплыть. Найдите открытый участок воды.
ent-WGActionSwim = Плавание
    .desc = Нырнуть или вернуться на поверхность.
wg-liquids-dive-help = Нырнуть ко дну. Без запаса воздуха вы сможете задерживать дыхание, пока хватает выносливости.
wg-liquids-rise-help = Подняться на { $depth } м к поверхности. Сверху должна быть открытая вода.
wg-liquids-under-land = Над вами скала. Выплывите из-под острова.
wg-liquids-shelter = Островное убежище на Neris
wg-liquids-pontoon = Понтон «Крачка»
wg-liquids-wreck = Затонувший исследовательский катер
# SCM-start
wg-liquids-dive-log = Журнал погружений с понтона
wg-liquids-dive-log-content =
    Понтон "Крачка". Последние замеры
    Азимуты даны от центра понтона по часовой стрелке от севера.

    Исследовательская станция. Курс { $stationBearing }°, расстояние { $stationRange } м. Глубина у станции 3 м.
    Затонувший катер. Курс { $wreckBearing }°, расстояние { $wreckRange } м. Глубина в жёлобе 8 м.

    Проверьте запас кислорода перед погружением. Оставьте воздух на обратный путь.
# SCM-end
ent-WGMarineLight = каютный светильник
    .desc = Герметичный светильник с собственным питанием для прибрежных построек.
wg-liquids-sand-bed = песчаная отмель
wg-liquids-reef-bed = каменистый риф
wg-liquids-channel-bed = подводный канал
wg-liquids-trench-bed = базальтовый жёлоб
wg-liquids-island-base = скальное основание острова
wg-liquids-seabed-anchored = Корабль лежит на дне. Взлёт невозможен.
ent-WGBilgePump = трюмный насос
    .desc = Откачивает воду за борт. Закрепите на палубе, подключите питание и загерметизируйте отсек.
ent-WGBilgePumpMachineCircuitboard = плата трюмного насоса
    .desc = Печатная плата для сборки трюмного насоса.
wg-bilge-offline = Закрепите насос на палубе и подключите питание.
wg-bilge-running = Насос откачивает воду за борт.
wg-bilge-blocked = [color=orange]Водозабор перекрыт.[/color]
wg-bilge-seabed = [color=orange]Водозабор выходит на дно. Настелите сплошной пол внутри герметичного отсека и закрепите на нём насос.[/color]
wg-bilge-ingress = [color=orange]В отсек всё ещё поступает забортная вода.[/color]
wg-bilge-checking = Датчик проверяет отсек на протечки.
wg-bilge-isolated = Датчик не обнаружил притока забортной воды.
wg-bilge-ready = Насос подключён и готов к откачке.
ent-WGLifeJacket = спасательный жилет
    .desc = Удерживает голову над водой даже при потере сознания. Для погружения понадобится запас воздуха.
wg-water-reading = Глубина воды { $depth } м, температура около { $temperature } °C.
wg-water-east = Течение уносит на восток.
wg-water-west = Течение уносит на запад.
wg-water-north = Течение уносит на север.
wg-water-south = Течение уносит на юг.
wg-water-contaminated = [color=yellow]В воде заметны примеси.[/color]
wg-hull-monitor = Аварийная сигнализация
wg-hull-leak = Обнаружена течь. Корпус затоплен на { $percent }%. Заделайте пробоину.
wg-hull-danger = Корпус затоплен на { $percent }%. Включите насосы и загерметизируйте отсеки.
wg-hull-sinking = Корпус затоплен на { $percent }%. Корабль теряет плавучесть!
wg-liquids-habitat = Подводная исследовательская станция Neris
wg-liquids-gather = Собрать образец со дна
wg-liquids-lift-blocked = Переместите груз на дно под открытой водой. Внутри никого не должно быть. Закройте контейнер.
wg-liquids-deflate = Срезать подъёмный мешок
ent-WGReefSample = образец рифового коралла
    .desc = Хрупкая веточка веерного коралла с рифа.
ent-WGLiftBag = подъёмный мешок
    .desc = Прикрепите одноразовый мешок к предмету или закрытому ящику на дне, чтобы поднять его на поверхность. На палубе срежьте мешок.
wg-liquids-bag-attached = Надутый мешок удерживает груз на плаву. Срежьте его на суше.
ent-WGFishClam = моллюск
    .desc = Свежий двустворчатый моллюск.
ent-WGFishOyster = устрица
    .desc = Свежая устрица.
ent-WGJunkAlgae = водоросли
    .desc = Пучок съедобных водорослей.
