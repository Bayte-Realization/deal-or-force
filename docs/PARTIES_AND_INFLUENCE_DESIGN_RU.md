# Партии и иностранное влияние: проект для PortAlpha 0.10.0.5

Проект, а не код. Составлен 7 декабря 2026 года по `dof-next` @ `31c864d6`. `S/` — это
`Scripts/Simulation/`, `U/` — `Scripts/ui/`. Номера строк относятся к этому коммиту, перед
правкой их нужно сверить.

В документе две системы:

1. **Партии** (`PartyPolitics`): популярность идеологий с памятью, партии с платформой
   «идеология + форма правления», выборы, на которых голосуют за партии, коалиции, новые поля
   идеологий и форм правления.
2. **Влияние** (`ForeignSway`, в интерфейсе «Влияние»): направленное присутствие одной страны в
   другой, программы с ценой, три порога, ответные меры у каждой страны.

За основу партий взят проект «cost»: смесь по регионам, не больше шести партий, драйверы в
данных. За основу влияния взят проект «player»: одна ставка на направление, три порога с
запасом, ответные меры у всех. Идеи, взятые из других проектов, отмечены в тексте пометкой
«из проекта …». Ответы на риски, которые назвали судьи, сведены в таблицы I.10 и II.11.

В формулах, коде и данных дробная часть отделяется точкой, в тексте — запятой.

## 0. Главные решения

1. Строй страны меняет одна функция, `PoliticsCore.SetRegime`. Первый шаг сборки переводит на
   неё 19 файлов, которые сейчас пишут `Nation.Government` и `Nation.Ideology` напрямую;
   поведение при этом не меняется.
2. Популярность идеологий хранится: доля на идеологию с памятью и толчками от событий.
   `PoliticalMood.Shares` остаётся целью, к которой эту долю сдвигают условия.
3. Партия — пара «идеология + желаемая форма правления» с поддержкой, организацией и
   сплочённостью. На страну не больше шести партий. Партии основываются, раскалываются,
   сливаются и распускаются по правилам, броски делает `Escalation.Roll`.
4. Выборы идут по сегодняшнему календарю (`Nation.NextElectionDay`, сроки в `common/rulers`),
   но голоса отдаются партиям. Места, коалиция и курс правительства следуют из результата.
   `ElectoralPolitics.Alternate` и списки форм правления в коде заменяются данными.
5. В 0.10.0.5 каталог идеологий и оси не меняются: новых идеологий и третьей оси нет. Нативное
   ядро мнений и порог мандата `PoliticalMoodMandateMultiple / N` остаются прежними.
6. Влияние хранится только у цели: до шести записей `SwayStake` на страну, программы — битовая
   маска в записи. В мнение влияние входит одним слагаемым через управляемый вход
   `BaseReasonSum`, нативное ядро не меняется.
7. Влияние само власть не меняет. Оно сдвигает популярность идеологий и поддержку партий через
   два вызова только для чтения. Власть меняют выборы, переворот, переходы `GovernanceEvents` и
   политическая ветка подчинения, и каждый из них вызывает `SetRegime`.
8. У игрока и компьютера одни команды, один `Refusal()` и одни цены. Компьютер решает раз в
   месяц в свой день (`MovementRules.OnItsDay`) и смотрит короткий список кандидатов, а не все
   пары стран.
9. Скаляры лежат в `common/defines`, их меняет `--define` в A/B-замерах. Таблицы лежат в
   `common/parties`, `common/foreign_sway`, `common/ideologies`, `common/governments`.
10. Новые сведения выводятся в существующих окнах: досье (вкладки «Общество» и «Дипломатия»),
    вкладка «Правление» окна страны, категория законов, второе состояние дипломатического
    режима карты. Новых панелей нет. На экране в покое кнопок не прибавляется, в открытом
    досье — не больше одной новой кнопки на вкладку.
11. Бюджет в день на ядре ПК: партии ≤ 0,15 мс, влияние ≤ 0,15 мс; на S22 — ≤ 0,4 и ≤ 0,5 мс.
    Постоянного мусора нет.

## 1. Общее для обеих систем

### 1.1 Имена

- Партии: статический класс `PartyPolitics`, состояние страны `PartySystemState`, партия
  `Party`, команды `…PartyCommand`. Слова Faction и Bloc заняты: `Factions` (`S/Factions.cs:131`) —
  силы де-факто 2024 года, `PoliticalBloc` — доли когорт, `SubjectBlocs` — слияние администраций
  подданных.
- Влияние: `ForeignSway`, `SwayStake`, `SwayProgrammeDefinition`, `SwayCommand`, папка
  `common/foreign_sway`. Слово Influence занято: `InternationalOrganizations.Influence` (`:156`) —
  вес ВВП и армии для выбора лидера организации.

### 1.2 Одна функция смены строя

```csharp
public static string SetRegime(Campaign c, Nation n, string government, string ideology,
    RegimeCause cause, int actorId = -1, string partyId = null)
```

Функция:

- проверяет id по каталогам и возвращает причину отказа строкой, как `Refusal`; если ничего не
  меняется, ничего не делает;
- пишет `Government` и `Ideology`, ставит `PoliticsChangedDay`, запоминает `PreviousIdeology` и
  `PreviousIdeologyDay` (новые поля, они нужны периоду привыкания, I.3.5);
- обновляет модификаторы, как сейчас делает `ChangePolitics` (`S/GovernanceCore.cs:110`);
- пишет публичную строку хроники: `regime_changed` при смене формы правления, `course_changed`
  при смене только идеологии; в строке причина и действующая страна;
- вызывает `PartyPolitics.OnRegimeChanged` (находит или основывает правящую партию) и
  `ForeignSway.OnRegimeChanged` (II.3.6).

`RegimeCause`: `Election`, `Coalition`, `CourseChange`, `Reform`, `ConstituentElection`, `Coup`,
`CovertCoup`, `Ultimatum`, `Overlord`, `CivilWar`, `StateFailure`, `Succession`, `Transition`
(переходы `GovernanceEvents`), `Secession`, `Console`.

На `SetRegime` переходят все игровые писатели: `Coups.cs:328`, `CovertOperations.cs:488`,
`ElectoralPolitics.cs:326/337`, `Rulers.cs:821`, `SubjectCore.cs:669`, `UltimatumDemands.cs:427`,
`Factions`, `CivilWarOutbreak`, `StateFailure` (шесть мест), `SubjectInteractions` (четыре),
`LandArrangements`, `MovementPower`, `SecessionEvents`. `ChangePolitics` и `ChangePoliticsCommand`
(`:135`) становятся её обёртками. Напрямую поля пишут только загрузчики начального состояния:
`HistoryDataLoader`, `ScenarioCatalog`, `CountryEditorDocument`.

### 1.3 Детерминизм

Новый код не берёт `campaign.Random`. Броски делает `Escalation.Roll(seed, a, b, day, salt)`
(`S/Escalation.cs:928`); соли партий — `0x5A00–0x5AFF`, влияния — `0x5B00–0x5BFF`. Когда
`GovernanceEvents` переделывается под давление на режим (I.3.7), его `campaign.Random` (`:269`,
`:271`) тоже заменяется на `Escalation.Roll`, а статический список `Recent` (`:99`) переносится
в `Campaign`. Страны обходятся по `Id`, партии и ставки хранятся в `List` с устойчивым
порядком.

### 1.4 Проходы

- `SimulationPass.Parties` — 13-й член перечисления (`S/ModSimulationPasses.cs:15`), идёт сразу за
  `PoliticalMood` (`Campaign.TickStages.cs:1375`).
- `SimulationPass.ForeignSway` — 14-й, идёт сразу за тайными операциями (`:1174`) и до
  политического настроения. Партии страны в тот же день читают свежий толчок.

В обоих проходах страна обрабатывается в свой день: `(day + id) % 7 == 0`. Каждые 16 стран и
по `Campaign.StageOverdue()` проход уступает кадр. Мод заменяет любой из двух проходов через
`ReplaceSimulationPass` (`Scripts/Modding/ModContracts.cs:121`).

### 1.5 Выключатели и настройка кампании

- В `common/mechanics/00_mechanics.json` появляются `"parties"` (группа government) и
  `"foreign_sway"` (группа diplomacy), их читает `MechanicFeatures.Bind`. С выключенными партиями
  работает сегодняшний код (`Alternate`, запасные списки идеологий); такой прогон служит
  контрольным в замерах. С выключенным влиянием его слагаемые равны нулю.
- Настройка кампании `PoliticsStrikesPlayers` устроена как `CivilWarStrikesPlayers`
  (`S/CivilWarOutbreak.cs:41`) и по умолчанию включена. Она решает, касаются ли страны игрока
  переходы `GovernanceEvents`, дрейф идеологии при наследовании и переворот с иностранной
  поддержкой. Выборы, коалиции и влияние касаются игрока при любом её значении. Значение по
  умолчанию — вопрос IV.1.

---

## Часть I. Партии, популярность идеологий, идеологии и формы правления

### I.1 Что видит и делает игрок

Сейчас вся популярность идеологий — это мгновенный `PoliticalMood.Shares`: у него нет памяти,
нет партий и нет внешнего вклада, а игрок видит его только в классическом окне кризисов.
После этой работы цепочка такая:

| Причина | Что видно | Следствие | Что может игрок |
|---|---|---|---|
| Цены, безработица, война, уровень жизни, законы, события хроники, чужое влияние | Популярность идеологий и партий; у каждой партии две главные причины | Выборы, коалиции, расколы, давление подполья на режим | Собрать коалицию, запретить или легализовать партию, назначить досрочные выборы, провести кампанию, сменить курс, провести реформу строя |

Что видно:

- **Досье любой страны, вкладка «Общество».** Карточка «Политика» встаёт на место двух плашек
  строя (`U/Shell/ShellCountryDossierView.cs:211-212`). Сверху полоса популярности идеологий в их
  цветах, у пяти крупнейших подписаны проценты. Под ней три крупнейшие партии: цвет, название,
  плашки «идеология · форма правления», процент, стрелка за 30 дней. Кнопка «Все» раскрывает
  список до шести партий и показывает переключатель «по партиям / по идеологиям». Нажатие на
  строку показывает две главные причины («+3,1 · цены», «−1,8 · усталость от войны»),
  организацию, сплочённость, места, правителя от этой партии и долю иностранной поддержки.
- **Подполье и иностранная поддержка в чужой стране** показываются диапазоном («≈ 10–20%»), пока
  сеть разведки там слабее `IntelInspectStrength` (0,35). Так уже устроен осмотр досье
  (`S/CampaignIntel.cs:31`).
- **Опрос** за 90 дней до выборов: доли легальных партий и разброс.
- **Результаты** в `ElectionsUI`: голоса, полоса мест, коалиция.
- **Хроника и новости:** выборы, коалиция, основание и раскол партии, запрет, реформа строя.

Действия игрока собраны в окне страны на вкладке «Правление» (I.6).

Сегодня игрок меняет идеологию и форму правления в любой момент за стабильность и перерыв в
180 дней (`PoliticsCore.Refusal`, `:377`), а компьютер этой кнопкой не пользуется. С партиями
кнопка подчиняется правилам компьютера: курс меняется на соседнюю идеологию, а реформе строя
в многопартийной системе нужны места в парламенте (I.3.5). Это вопрос IV.2.

### I.2 Модель

`Nation.Parties` типа `PartySystemState`, по образцу `NationalCourseMemory`
(`S/NationalCourses.cs:19`):

```csharp
public sealed class PartySystemState
{
    public bool Initialized;
    public int LastReviewDay = -1;
    public float[] Popularity;        // доля каждой идеологии, порядок Campaign.PartyIdeologyOrder, сумма 1
    public float[] Shock;             // толчки от хроники, затухают каждую неделю
    public byte[] DemandMonths;       // сколько месяцев подряд у идеологии нет своей партии
    public List<Party> Parties = new(6);
    public float Unrepresented;       // доля, которой не за кого голосовать
    public string GoverningIdeology = "";   // курс, записанный при сборке правительства
    public float RegimeSupport, RegimePressure;
    public int NextPartySerial;
    public int GovernmentFormedDay = -1;
    public int CoalitionDeadlineDay = -1;   // срок на поиск партнёра после распада
    public int SnapElectionDay = -1;        // досрочные выборы, если назначены
}

public enum PartyStatus { Legal, Underground, Banned }
public enum PartyRole { Opposition, Partner, Ruling, Wing }

public sealed class Party
{
    public string Id = "";            // "SRB.p7"
    public string Template = "";      // id шаблона; "" — имя из общих образцов
    public string Ideology = "", Platform = "";   // платформа — id формы правления
    public string NameKey = "", NameArg = "";
    public PartyStatus Status;
    public PartyRole Role;
    public float Support, Momentum, Organisation = .3f, Cohesion = .7f, Seats;
    public float ForeignSupport;      // часть Support, созданная из-за рубежа (II.4)
    public int FoundedDay, RulingSinceDay = -1, WeakMonths;
    public string MovementId = "";    // связь с существующим движением
    public string PromiseId = "";     // условие партнёра по коалиции
    public byte[] History = new byte[12];   // доли по месяцам ×250, для стрелки
    public byte CauseKind1, CauseKind2;
    public float CauseValue1, CauseValue2;
}
```

- `Campaign.PartyIdeologyOrder` (`string[]`) — порядок идеологий, в котором записаны массивы
  всех стран. Если при загрузке каталог другой (мод добавил или убрал идеологию), массивы один
  раз переставляются по id. Доля пропавшей идеологии делится между остальными пропорционально,
  новая идеология получает нижний порог, партии пропавшей идеологии распускаются.
- Люди остаются в `Rulers`. Появляются сохраняемые поля `Nation.HeadOfStatePartyId` и
  `Nation.HeadOfGovernmentPartyId` рядом с `HeadOfStateName` (`S/Rulers.cs:26-34`), у
  `LeaderProfile` появляется член `PartyId`. Отдельных лидеров партий нет.
- Движения нового состояния не получают. Полоса идеологий движения считается при открытии
  окна: средняя `PoliticalMood.RegionShares` по его регионам, взвешенная его `Support`.

### I.3 Правила и формулы

#### I.3.1 Популярность идеологий (раз в неделю, в день страны)

1. **Цель от условий** — смесь по регионам:

   ```
   T_i = Σ_r w_r · softmax_i( −(|E_r − E_i| + |A_r − A_i|) / (τ · breadth_i) )
   ```

   `(E_r, A_r)` — `PoliticalMood.RegionPositionWithLaws` (`S/PoliticalMood.cs:197`), законы в ней
   уже учтены; `w_r` — доля населения региона в стране; `τ` — `PoliticalMoodTemperature` (0,5);
   `breadth_i` — ширина идеологии из данных, по умолчанию 1. Смесь показывает расколотую страну,
   где в одних регионах одни взгляды, в других — другие. Средняя позиция по стране этого не
   показала бы.

2. **Драйверы:**

   ```
   D_i = Σ_k push_ik · clamp((v_k − above_ik) / span_ik, 0, 1)
   ```

   Для порога снизу вместо `v_k − above` берётся `below − v_k`. Значения `v_k` — значения страны
   из `ScriptedTriggers` (`inflation`, `stability`, `standard_of_living`, `literacy`,
   `war_support`, `public_debt` и другие, `S/ScriptedTriggers.cs:435+`). В `ScriptedTriggers`
   добавляются значения, которых сейчас нет: `unemployment` (1 − `EmployedShare`),
   `urbanisation`, `debt_ratio`, `war_lost_recent` (1 в течение 730 дней после мира, подписанного
   проигравшей стороной, затем линейно до 0) и `occupied_share`. Загрузчик отвергает драйвер с
   неизвестным именем значения и пишет ошибку данных, поэтому драйвер не может молча читать
   ноль. Религиозность и беженцы в 0.10.0.5 не добавляются.

3. **Толчки от хроники.** `WorldChronicle.Record` (`S/WorldChronicle.cs:19`) для публичной строки
   вызывает `PartyPolitics.Witness` рядом с `SocialMemory.Witness` и `NationalCourses.Witness`.
   Это один поиск в словаре «вид строки → список (идеология, величина, сторона)», построенном при
   загрузке из полей `shocks` идеологий; вид без реакций отсекается этим же поиском.
   `Shock_i += величина`, на каждом обзоре `Shock_i ×= ShockKeep` (0,75).

4. **Внешний толчок** `F_i` = `ForeignSway.IdeologyPull(n)[i]` (II.4), не больше
   `ForeignPullWeeklyCap` (0,015) на идеологию в неделю.

5. **Обновление:**

   ```
   P_i ← P_i + (norm(T_i · (1 + D_i)) − P_i) · 7 / PopularityResponseDays + Shock_i + F_i
   P_i ← max(P_i, PopularityFloor), затем нормировка до суммы 1
   ```

   `PopularityResponseDays` = 140: за 14 недель доля проходит примерно половину пути до цели.
   `PopularityFloor` = 0,005, поэтому почти исчезнувшая идеология может вернуться.

Мандат (`PoliticalMood.Mandate`, `:289`) с шага 5 сборки читает сохранённую популярность
правящей идеологии вместо мгновенной доли. Порог радикализации `2 / N` не меняется, потому что
не меняется N. Переход стоит за переключателем `MandateFromPopularity`, разницу показывает
`SimBench --soak` до и после.

#### I.3.2 Партии (в тот же обзор)

1. **Какие формы правления хотят люди:**

   ```
   G_g = norm( Σ_i P_i · pref_i(g) · appeal_g )
   ```

   `pref_i(g)` — вес из `prefers_governments` идеологии: список означает вес 1, форма вне списка
   получает `PlatformOutsideWeight` (0,15). `appeal_g` — произведение множителей `appeal_when`
   формы правления, условия которых выполнены (например, хунта ×1,5 при `war_lost_recent > 0.5`).

2. **Притяжение партии p:**

   ```
   A_p = [Σ_i P_i · exp(−d(i, p) / τ)] · G_platform^γ · (0.5 + Org_p) · (0.75 + 0.25 · Coh_p)
         · status_p · inc_p · region_p · (1 + BackingAppeal · b_p)
   ```

   - `d(i, p)` — L1-расстояние между позицией идеологии i и идеологии партии, как в `Shares`
     (`S/PoliticalMood.cs:155-167`); `γ` = `PlatformWeight` (0,5).
   - `status`: легальная 1, подпольная 0,4, запрещённая 0,15.
   - `inc` у правящей партии равен `(0.8 + 0.4 · approval) · (1 − min(0.3, PartyFatigue · лет у
     власти))`, у партнёра по коалиции — половине отклонения этого множителя от 1, у остальных — 1.
     `approval` — `ElectoralPolitics.Approval` (`:118`), `PartyFatigue` = 0,04 в год.
   - `region` = 1, кроме партий, связанных с движением: у них это доля населения в регионах, где
     `Support` движения больше 0,1. Такая партия не набирает голосов там, где движения нет.
   - `b_p` — иностранная поддержка партии из `ForeignSway.PartyBacking` (II.4), от 0 до 1;
     `BackingAppeal` = 0,3.

   Для тех, кому не за кого голосовать, считается
   `A_0 = Σ_i P_i · exp(−UnrepresentedDistance / τ)`, `UnrepresentedDistance` = 0,9.

3. **Цель доли:** `S*_p = A_p / (A_0 + Σ_q A_q)`.

4. **Волны вместо плавного скольжения:**

   ```
   M_p ← keep · M_p + (1 − keep) · (S*_p − S_p)
   S_p ← S_p + M_p
   ```

   `keep` = `PartyMomentumKeep` (0,6). Затем доли нормируются, `Unrepresented = 1 − Σ S_p`.

5. **Причины.** На каждом обзоре считается вклад каждого множителя в изменение `ln A_p` с
   прошлого обзора: условия (`T`), самый сильный драйвер (`D`), толчок, внешний толчок,
   правление (`inc`), статус, организация, иностранная поддержка. Два самых больших по модулю
   записываются в `CauseKind1/2` и `CauseValue1/2`. Видов причин меньше 16, у каждого своя строка
   перевода.

6. **Организация:** `Org ← Org + 0.05 · (√S + 0.3 · b + 0.1 · [у власти] − Org)`. Под запретом
   ещё −0,04 в неделю, в подполье −0,01, не ниже 0,05.

7. **Сплочённость** (из проекта «depth»): `Coh ← Coh + 0.02 · (0.7 − Coh)`. Сверх того:
   - −0,15 за проигранные выборы, −0,1 за выход из правительства, −0,25 за смену курса;
   - −0,01 в неделю, если вторая по вкладу идеология избирателей даёт не меньше 40% притяжения;
   - −0,01 в неделю в коалиции с партнёром дальше 0,6 по `IdeologicalDistance`;
   - +0,01 в неделю у власти со своим большинством.

8. **Опора режима и давление на него:**

   ```
   RegimeSupport  = Σ S_p · [platform_p = Government]
   RegimePressure = Σ S_p · Org_p · [platform_p ≠ Government] · (1 − consent_g · [легальна])
   ```

   В свободной системе легальная оппозиция почти не давит: её недовольство выходит на выборах.

9. **История.** На первом обзоре месяца `History` сдвигается на ячейку, в последнюю пишется
   `round(S · 250)`.

#### I.3.3 Жизнь партий (раз в месяц, `OnItsDay(id, 30)`)

Каждый исход записывается публичной строкой хроники и строкой новостей (I.5).

- **Основание.** Нужно, чтобы `P_i − Σ S_p` (по партиям идеологии i) было больше
  `FoundingGap` (0,08) два месяца подряд (счётчик `DemandMonths`), было свободное место
  (`max_parties` формы правления, не больше `PartyMaximum` = 6) и
  `Roll(seed, id, i, day, 0x5A01) < FoundingChance` (0,5). Платформа — `argmax_g pref_i(g) · G_g`.
  Из шаблонов берётся подходящий по паре «идеология, платформа» с выполненным `trigger`, при
  равенстве — первый по id. Без шаблона имя собирается из общих образцов. При `party_system`
  `none` или `single` и при идеологии вне `allowed_ideologies` партия рождается подпольной.
- **Раскол.** Нужно `Coh < SplitCohesion` (0,3), `S > 0.10` и `Roll(…, 0x5A02) < SplitChance`
  (0,35). Уходит доля `(1 − Coh) · 0.4` поддержки и организации. Идеология новой партии —
  `split_toward` идеологии, если поле задано, иначе вторая по вкладу идеология избирателей. Если
  идеология та же, платформой становится вторая по `G` форма правления: так монархисты и
  республиканцы одной консервативной партии становятся двумя партиями. Сплочённость старой
  партии после раскола равна 0,6. Раскол правящей партии пересобирает правительство (I.3.4,
  «Распад коалиции»).
- **Слияние.** Две легальные неправящие партии с одной платформой, ближе `MergeDistance` (0,25),
  обе меньше 5%. Большая поглощает меньшую, организация складывается с потерей 30%, иностранная
  поддержка переходит к большей партии.
- **Роспуск.** Неправящая партия меньше 1% двенадцать месяцев подряд (`WeakMonths`).
  Организация переходит ближайшей партии. Если партию поддерживали из-за рубежа, программа
  заканчивается (II.3.7).
- **Крылья.** В однопартийной системе основание и раскол внутри правящей партии дают крыло
  (`Role = Wing`, не больше двух), а не новую партию. Крыло легально и в выборах не участвует,
  его вес решает курс при наследовании (I.3.6).

#### I.3.4 Выборы и коалиции

Календарь не меняется. Кто проводит выборы, решают `ElectoralPolitics.Eligible` (`:59`) и
должности в `common/rulers` (`RulerOfficeRule.TermDays`, `S/Rulers.cs:57`); дата —
`Nation.NextElectionDay`. Срок полномочий в формы правления не добавляется, чтобы не было двух
источников.

**Голоса** (`Hold`, `:174`) получают только легальные партии:

```
v_p = max(0, S_p + ElectionNoise · (2 · Roll(seed, id, serial_p, day, 0x5A10) − 1) · √S_p)
      + [правящая] · Control · ElectionControlWeight
```

`ElectionNoise` = 0,06: у партии с 25% это ±3 п. п. `Control` — `ElectionState.Control`
(`S/ElectoralPolitics.cs:27`), `ElectionControlWeight` = 0,15. Сторонники подпольных и
запрещённых партий не голосуют.

**Места** распределяются по полю `seats` формы правления:

- `proportional`: партии ниже порога `threshold` (0,05) мест не получают, остальные получают
  `v_p / Σ v`;
- `majoritarian`: `seats_p = v_p^k / Σ v^k`, `k` = 2,2.

**Коалиция.** Крупнейшая партия правит одна, если у неё больше 50% мест. Иначе она добавляет
легальных партнёров по возрастанию `IdeologicalDistance`, не дальше `CoalitionMaxDistance`
(0,6), пока не наберёт больше 50%. Если не набрала, правит меньшинством. Игрок 30 дней выбирает
партнёров сам с той же проверкой «больше 50%»; если не выбрал, применяется правило компьютера.

**Условие партнёра** (из проекта «readability»). Каждый партнёр требует одно обещание из
`promises` своего шаблона или своей идеологии, и оно выдаётся через `GovernmentPromises` с
обычным сроком и проверкой. Нарушенное обещание (`Broken`, `S/GovernmentPromises.cs:36`) выводит
партнёра из правительства.

**Распад коалиции.** Если после выхода партнёра или раскола у правительства 50% мест или
меньше, у него 90 дней на нового партнёра (`CoalitionDeadlineDay`). Не нашло — назначаются
досрочные выборы (`SnapElectionDay`).

**Курс правительства.** `pos_gov = Σ seats_p · pos(ideology_p) / Σ seats_p` по партиям
коалиции, кандидат — ближайшая к `pos_gov` идеология. Курс меняется, только если
`d(кандидат) + IdeologyHysteresis < d(нынешний курс)`, `IdeologyHysteresis` = 0,1. Новый курс
ставит `SetRegime(…, Election)` или `SetRegime(…, Coalition)`. Курс считается только при сборке
правительства, а не каждую неделю. При своём большинстве курс — идеология партии.

**Кто правит.** `ElectoralPolitics.Transfer` называет преемника из победившей партии, и
`HeadOfGovernmentPartyId` (при недвойной должности — `HeadOfStatePartyId`) получает id партии.
Если правящая партия удержала власть, правитель остаётся по сегодняшним правилам.

**Парламент** (`ParliamentState`, `S/ParliamentaryPolitics.cs:17`). Доля правящих равна местам
коалиции, доля оппозиции — остальным местам. Пацифистская доля по-прежнему раз в 30 дней
сдвигается к цели (`:84-111`), но цель теперь

```
max(сегодняшняя цель от усталости, долга и дефицита, Σ seats_p · dovish_p)
```

Между выборами доля не замирает, мандат мира работает как сейчас.

**Опрос.** За 90 дней до выборов показываются `S_p / Σ S` легальных партий и разброс
`±ElectionNoise · √S_p`. Сам бросок не раскрывается.

**Отказ от результата** (`ElectionAction.RefuseResult`) стоит столько же, сколько сейчас, и
одинаково для всех.

С включёнными партиями `Alternate` (`:316`) не вызывается: курс приходит только из коалиции.
Набор `Democracies` (`:296`) заменяется полем `party_system`. `DemocraticFallbackCreed` (`:307`)
остаётся только для кампании с выключенными партиями.

#### I.3.5 Курс, реформа строя и период привыкания

- **Инвариант:** `Nation.Ideology == Parties.GoverningIdeology`. Оба поля ставит `SetRegime`.
- **Смена курса** (`ChangeCoursePartyCommand`). Правящая партия переходит на идеологию j с
  `IdeologicalDistance(i, j) ≤ CourseShiftDistance` (0,3). Это шаг между соседями: либерализм и
  консерватизм — 0,28, социал-демократия и социализм — 0,25; от коммунизма до либерализма (0,70)
  нужно три шага. Цена: сегодняшний `PoliticsCore.ChangeCost` (`:397`), −0,25 сплочённости,
  перерыв 180 дней (`Refusal`). В коалиции курс пересчитывается по новым позициям, и партнёр,
  оказавшийся дальше `CoalitionMaxDistance`, выходит.
- **Конституционная реформа** (`ConstitutionalReformCommand(g)`):
  - при `party_system: multi` форма g должна быть платформой правящей партии, а у коалиции
    должно быть не меньше `amend_share` мест (0,66);
  - при `none` и `single` форма g должна входить в `prefers_governments` правящей идеологии или
    быть платформой правящей партии; `amend_share` = 0.

  Цена — сегодняшние `ChangeCost` и перерыв. Платформа правящей партии становится g.
- **Период привыкания.** Читатели, которые по расстоянию идеологий что-то разрывают (разрыв
  союза в `AllianceMaintenance`, выход из организации), переходят на
  `PoliticsCore.SettledDistance(a, b)` = `min(d(сейчас), d(с прежней идеологией))` на
  `IdeologyGraceDays` (365) после смены курса по выборам. Мнение и `Affinity` остаются на
  `IdeologicalDistance`, поэтому `Explain` и пакетный расчёт ядра (`S/OpinionCore.cs:635-690`)
  по-прежнему дают одно число.
- **Переворот** (`Coups.Seize`, `:320`) ставит платформу партии с самой сильной опорой в армии:
  легальной или подпольной партии с наибольшим `S · Org` среди идеологий с `authority ≥ 0.5`. Если
  такой нет, основывается офицерская партия (`military_junta` + `nationalism`).
- **Тайный переворот** (`S/CovertOperations.cs:481-488`) ставит партию идеологии заказчика или
  основывает её. Сейчас он пишет мнение пары напрямую (+40), а следующий проход мнений это
  число пересчитывает. Вместо прямой записи ставится причина мнения `helped_us_to_power`.

#### I.3.6 Формы правления, которые играются по-разному

Каждая форма включается своим подшагом сборки (шаг 8) через поля данных.

| Форма | Поля | Как играется |
|---|---|---|
| `parliamentary_republic`, `constitutional_monarchy`, `federation`, `direct_democracy` | `multi`, парламент, пропорциональные места | Коалиции, условия партнёров, реформа при 2/3 мест |
| `presidential_republic` | `multi`, парламент, мажоритарные места | Партий меньше, чаще правит одна; запрет возможен, но дорог |
| `one_party_state` | `single` | Легальны только правящая партия и до двух её крыльев. При наследовании (`Rulers`) курс нового правителя — идеология крыла, если крыло сильнее ядра на `WingTakeoverMargin` (0,1). Это заменяет `Rulers.SuccessionDriftCreed` (`S/Rulers.cs:792`) |
| `absolute_monarchy`, `theocracy`, `technocracy` | `none` | Легальных партий нет, оппозиция в подполье. При наследовании курс — самая популярная идеология из `allowed_ideologies` не дальше `SuccessionDriftDistance` (0,3); если такой нет, курс прежний. Это заменяет тот же список в коде |
| `military_junta` | `none`, `consent` 0,1 | Давление на режим растёт вместе с подпольем. Решение «Вернуть гражданское правление» переводит страну во временное правительство с учредительными выборами через 180 дней |
| `provisional_government` | `multi`, `constituent_election_days` 365 | Одни учредительные выборы. Форма правления после них — платформа крупнейшей партии коалиции, `SetRegime(…, ConstituentElection)` без `ChangeCost` |

`ParliamentaryPolitics.Eligible` (`:50`) читает поле `parliament`. Референдумы и вето враждебной
палаты переносятся на следующие версии.

#### I.3.7 Давление на режим и подполье

- В `ScriptedTriggers` появляются значения страны `regime_pressure`, `regime_support`,
  `ruling_party_support` и `ideology_popularity.<id>`. Приставка с точкой устроена как у
  `stockpile.` (`S/ScriptedTriggers.cs:407-411`). События, решения и обещания могут их проверять.
- У разборщиков `GovernanceEvents` (`:154`) и `common/coups` свои словари условий, поэтому в них
  добавляются явные условия `regime_pressure_above` и `regime_support_below`. У перехода может
  быть цель `"target": "strongest_platform"`: платформа партии с наибольшим `S · Org` среди
  партий, чья платформа не совпадает с формой правления.
- Подпольная или запрещённая партия с `S > 0.2` и связанным движением (`MovementId`) каждую
  неделю добавляет `S · MovementFeed` (0,01) к поддержке этого движения (`Movement.Support`,
  `S/Movements.cs:260`) в регионах, где её идеология популярнее среднего по стране. Дальше
  работают существующие `Movements`, `Coups` и `CivilWarOutbreak`; нового кода войны нет.
- **Запрет** (`BanPartyCommand`): статус «запрещена», стабильность
  −`BanStabilityCost · (1 + 2 · consent_g)` (`BanStabilityCost` = 0,04), причина мнения
  `banned_kin_party` у стран, где правит та же идеология. Популярность партии остаётся: запрет
  меняет то, за кого можно голосовать, а не то, что люди думают. Организация падает, давление на
  режим растёт.

### I.4 Как компьютер пользуется теми же правилами

Все действия — команды с одним `Refusal()`: `BanPartyCommand`, `LegalisePartyCommand`,
`FormCoalitionPartyCommand`, `SnapElectionPartyCommand`, `CampaignPartyCommand`,
`ChangeCoursePartyCommand`, `ConstitutionalReformCommand`. Кнопки игрока и компьютер
(`PartyPolicy.Choose`) выдают одни и те же команды.

`CampaignPartyCommand` (из проекта «readability») даёт правящей партии +0,02 к `Momentum` за
`PartyCampaignCost` (40 политических очков), перерыв 120 дней. Закон `media_directed` удваивает
эффект, `media_plural` уменьшает его вдвое.

Компьютер решает раз в месяц в свой день, броски делает `Escalation.Roll`, цены те же:

| Команда | Когда компьютер её выдаёт |
|---|---|
| Запрет | `may_ban_parties`, платформа партии не совпадает с формой правления, `S · Org > BanThreshold / ban_tendency` правящей идеологии (`BanThreshold` = 0,06), стабильность ≥ 0,3 |
| Легализация | запрещённая партия с `S > 0.25`, стабильность < 0,3, `ban_tendency` правящей идеологии < 0,5 |
| Досрочные выборы | правящая партия впереди следующей на 8 п. п., до срока больше года, войны нет |
| Коалиция | ближние партнёры (I.3.4) |
| Кампания | до выборов меньше 180 дней, по опросу у правящей партии меньше 45% |
| Смена курса | больше 55% притяжения правящей партии даёт соседняя идеология, перерыв прошёл |
| Реформа строя | платформа правящей партии не совпадает с формой правления, мест не меньше `amend_share`, стабильность ≥ 0,4 |

Готовность запрещать и проводить реформы зависит ещё от характера страны
(`common/ai_strategy/01_characters.json`, поле `aggression`).

Исключения для игрока (`GovernanceEvents.cs:236`, `ElectoralPolitics.cs:318`, `Rulers.cs:838`)
снимаются, вместо них действует настройка `PoliticsStrikesPlayers` (1.5). За игрока компьютер
команд не выдаёт.

### I.5 Файлы данных

Комментарии `//` разрешены, как в остальных файлах `common`.

**`game/common/ideologies/00_ideologies.json`** — новые поля; старые не меняются.

| Поле | Смысл | По умолчанию |
|---|---|---|
| `breadth` | ширина в смеси по регионам | 1 |
| `prefers_governments` | список или словарь «форма → вес» | список означает вес 1 |
| `drivers` | `[{value, above или below, span, push}]` | пусто |
| `shocks` | «вид строки хроники → величина»; `@target` — для страны-цели строки | пусто |
| `split_toward` | куда уходит раскол | вторая идеология избирателей |
| `dovish` | доля мест партии в пацифистском крыле | 0.2 |
| `ban_tendency` | склонность правящей идеологии запрещать | 0.3 |
| `backlash_target` | сюда идёт обратный толчок после раскрытого вмешательства (II.3.6) | false |
| `promises` | обещания, которых требует партнёр этой идеологии | пусто |

```jsonc
"nationalism": {
  // ... существующие поля без изменений ...
  "breadth": 1.0,
  "prefers_governments": { "presidential_republic": 1.0, "one_party_state": 0.7,
                           "military_junta": 0.5, "absolute_monarchy": 0.4 },
  "drivers": [
    { "value": "war_lost_recent", "above": 0.0,  "span": 1.0,  "push": 0.35 },
    { "value": "occupied_share",  "above": 0.02, "span": 0.20, "push": 0.30 },
    { "value": "unemployment",    "above": 0.08, "span": 0.12, "push": 0.15 }
  ],
  "shocks": { "war_started@target": 0.03, "embargo_started@target": 0.015, "sovereign_default": 0.01 },
  "split_toward": "fascism",
  "dovish": 0.05,
  "ban_tendency": 0.6,
  "backlash_target": true,
  "promises": ["restore_order"]
}
```

**`game/common/governments/00_governments.json`** — новые поля.

| Поле | Значения | Что заменяет |
|---|---|---|
| `party_system` | `none`, `single`, `multi` | набор `Democracies` (`S/ElectoralPolitics.cs:296`) |
| `parliament` | `true` / `false` | набор в `ParliamentaryPolitics.Eligible` (`:50`) |
| `seats` | `{rule: proportional или majoritarian, threshold}` | — |
| `max_parties` | до 6 | — |
| `amend_share` | доля мест для реформы, 0 — места не нужны | — |
| `may_ban_parties` | `true` / `false` | — |
| `consent` | 0–1: цена запрета и давление легальной оппозиции | — |
| `allowed_ideologies` | список, пусто — все | — |
| `appeal_when` | `[{value, above или below, factor}]` | — |
| `constituent_election_days` | только у временного правительства | — |
| `sway_openness` | 0–1, открытость влиянию (II.3.1) | — |

Форма правления из мода без новых полей работает как `party_system: none`. Наборы в коде
остаются запасным вариантом для форм с известными id, поэтому старые моды не ломаются.

```jsonc
"parliamentary_republic": {
  // ... существующие поля без изменений ...
  "party_system": "multi",
  "parliament": true,
  "seats": { "rule": "proportional", "threshold": 0.05 },
  "max_parties": 6,
  "amend_share": 0.66,
  "may_ban_parties": false,
  "consent": 0.9,
  "sway_openness": 1.0
},
"military_junta": {
  // ... существующие поля без изменений ...
  "party_system": "none",
  "parliament": false,
  "max_parties": 4,
  "amend_share": 0,
  "may_ban_parties": true,
  "consent": 0.1,
  "sway_openness": 0.4,
  "appeal_when": [
    { "value": "war_lost_recent", "above": 0.5,  "factor": 1.5 },
    { "value": "stability",       "below": 0.25, "factor": 1.3 }
  ]
}
```

**`game/common/parties/00_party_names.json`** — общие образцы имён по идеологии и платформе.
Значения — ключи перевода. Русские формы начинаются с существительного («Союз…», «Партия…»,
«Фронт…») и не длиннее 28 знаков, чтобы строка помещалась в 600 px. Страна в имя не входит:
досье и так её показывает.

```jsonc
{
  "patterns": {
    "liberalism": ["party_name.liberal_union", "party_name.freedom_party"],
    "nationalism|military_junta": ["party_name.officers_union"],
    "conservatism|absolute_monarchy": ["party_name.crown_union"],
    "*": ["party_name.peoples_party"]
  }
}
```

Перевод: `party_name.liberal_union` — «Союз либералов», `party_name.officers_union` — «Союз
офицеров», `party_name.crown_union` — «Союз за корону».

**`game/common/parties/10_templates.json`** — шаблоны партий. Пара «идеология, форма правления»
без шаблона собирает имя из образцов, поэтому мод с новой идеологией или формой правления
обходится без данных партий.

```jsonc
{
  "officers_union": {
    "ideology": "nationalism",
    "government": "military_junta",
    "names": ["party_name.officers_union"],
    "trigger": { "min_war_lost_recent": 0.3 },
    "promises": ["restore_order"]
  },
  "scottish_parliamentary_wing": {
    "ideology": "social_democracy",
    "government": "parliamentary_republic",
    "countries": ["GBR"],
    // Имя берётся у движения; иностранные программы такой партии недоступны.
    "movement": "scottish_civic_campaign",
    "promises": ["raise_the_floor"]
  }
}
```

**`game/history/parties/2024/*.json`** — необязательные стартовые партии. В основной игре
папка пустая, партии собираются при старте (I.7).

```jsonc
{
  "SRB": [
    { "ideology": "conservatism", "government": "parliamentary_republic",
      "name": "party_name.peoples_party", "support": 0.42, "ruling": true }
  ]
}
```

**`game/common/defines/109_parties.json`** — все скаляры части I.

```json
{
  "PartyMaximum": 6,
  "PopularityResponseDays": 140,
  "PopularityFloor": 0.005,
  "ShockKeep": 0.75,
  "ForeignPullWeeklyCap": 0.015,
  "PlatformOutsideWeight": 0.15,
  "PlatformWeight": 0.5,
  "PartyFatigue": 0.04,
  "BackingAppeal": 0.3,
  "UnrepresentedDistance": 0.9,
  "PartyMomentumKeep": 0.6,
  "FoundingGap": 0.08,
  "FoundingChance": 0.5,
  "SplitCohesion": 0.3,
  "SplitChance": 0.35,
  "MergeDistance": 0.25,
  "ElectionNoise": 0.06,
  "ElectionControlWeight": 0.15,
  "CoalitionMaxDistance": 0.6,
  "IdeologyHysteresis": 0.1,
  "IdeologyGraceDays": 365,
  "CourseShiftDistance": 0.3,
  "WingTakeoverMargin": 0.1,
  "SuccessionDriftDistance": 0.3,
  "BanStabilityCost": 0.04,
  "BanThreshold": 0.06,
  "MovementFeed": 0.01,
  "PartyCampaignCost": 40,
  "PollDays": 90,
  "MandateFromPopularity": true
}
```

**`game/common/opinion_modifiers/41_parties.json`**

```jsonc
{
  "banned_kin_party": {
    "name": "Banned a party of our ideology",
    "opinion": -15,
    "days": 1095,
    "decays": true,
    "max_stacks": 1
  }
}
```

**`game/common/news/00_news.json`** — строки важности: `regime_changed` 3, `course_changed` 2,
`election_result` 2, `party_split` 2, `party_banned` 2, `coalition_formed` 1, `party_founded` 1,
`party_merged` 0, `party_dissolved` 0. На полосу у карты попадают виды от 2 и всё о своей стране.

**`game/common/mechanics/00_mechanics.json`**

```jsonc
"parties": { "group": "government", "order": 65 }
```

**`game/common/governance/21_world_transitions.json`** и **`game/common/coups/00_coups.json`** —
новые условия у существующих записей:

```jsonc
"junta_restores_parliament": {
  // ... существующие поля ...
  "regime_pressure_above": 0.25,
  "target": "strongest_platform"
}
```

**`game/common/decisions/60_civic_decisions.json`** — решение `return_to_civilian_rule`: доступно
при `military_junta`, переводит страну в `provisional_government` через `SetRegime(…, Reform)` и
назначает учредительные выборы через 180 дней.

**`game/gui/20_campaign_structure.json`** — одна правка в строке 26:
`{"id":"Government","groups":["GOVERNMENT","PARTIES"]}`.

**Перевод.** Строки RU и EN; проверка `Tools/audit-localization.ps1 -Fail`.

### I.6 Интерфейс

| Место | Что добавляется | Кнопок в покое |
|---|---|---|
| Досье → «Общество» | Карточка «Политика» вместо двух плашек: полоса идеологий, три партии, «Все» | +1 («Все») |
| Досье движения | Та же полоса идеологий, без партий | 0 |
| Окно страны → «Правление» | Группа «Партии»: полоса мест, коалиция, опрос в последние 90 дней, команды | 0: в покое окно закрыто |
| `ElectionsUI` | Голоса по партиям, полоса мест, коалиция | 0 |
| Досье → «Дипломатия» | Строка в причинах мнения «Поддерживает партию „…“» и значок (часть II) | 0 |
| `SituationDesk` | Предупреждения о своей стране: по опросу коалиция теряет большинство; партнёр ушёл; от твоей партии откололось крыло | 0 |

Партии не получают своей вкладки в «Законах»: там уже пять вкладок, шестая сжала бы заголовки на
телефоне. Команды стоят во вкладке «Правление» окна страны. Классический `PoliticsUI` больше не
развивается, его кнопки смены строя вызывают новые команды.

Строки интерфейса обращаются к игроку на «ты»:

- «Выборы через 84 дня. Опрос: твоя партия — 31% (±4).»
- «Запретить „{0}“? Стабильность −{1}, страны с той же идеологией будут недовольны.»
- «Для реформы нужно 66% мест, у твоей коалиции {0}%.»
- «Партнёр ушёл из коалиции: ты нарушил обещание „{0}“.»
- «Большинства нет. Выбери партнёров за {0} дн., иначе коалиция соберётся по близости взглядов.»

Проверки: проход по размерам при 600 × 1080 на всех размерах интерфейса с названиями в 28 знаков
(в свёрнутой строке название обрезается многоточием, в раскрытой показывается целиком) и
`ui_census` в покое.

### I.7 Миграция сохранений

- У старого сохранения `Nation.Parties == null`. Состояние создаётся с `Initialized = false`, и
  первый обзор страны его заполняет:
  - `Popularity` = сегодняшний `PoliticalMood.Shares` через `SharesInto`, поэтому доли не
    прыгают;
  - правящая партия = (`Nation.Ideology`, `Nation.Government`), организация 0,6;
  - до четырёх партий из сильнейших идеологий с долей от 0,07 по убыванию, при равенстве — по
    id; идеологии, которые `party_system` не разрешает, получают подпольные партии;
  - поддержка считается по формуле I.3.2 один раз, без волны; места — по правилу мест;
  - если у правящей партии нет большинства, коалиция собирается по правилу I.3.4, но
    `GoverningIdeology` = `Nation.Ideology` до следующей сборки правительства;
  - `HeadOfGovernmentPartyId` = id правящей партии;
  - бросков нет, результат зависит только от сохранения.
- `Campaign.PartyIdeologyOrder` заполняется при загрузке.
- Новая кампания в день 0 заполняется так же, плюс необязательные партии из `history/parties`.
- `CampaignFingerprint.Society` (`:203`) получает `MixParties`: по каждой стране id правящей
  партии, число партий, `Popularity`, `Support` и `Seats` с округлением до 0,001,
  `GoverningIdeology`.
- Публичные поля сохраняются сами (`IncludeFields`, `S/SaveSystem.cs:120`). Числа при записи не
  округляются: иначе состояние после загрузки отличалось бы от состояния до сохранения.
- Объём: около 4,5 партии × ~500 байт JSON × 260 стран плюс массивы — около 0,6 МБ JSON до
  сжатия. Сохранения сжимаются (gzip или Brotli), повторяющиеся имена полей сжимаются хорошо.
  Объём после сжатия измеряется на шаге 5 и записывается в отчёт шага.

### I.8 Стоимость в день

| Работа | В день |
|---|---|
| Популярность: регионы стран дня × 12 экспонент | около седьмой части регионов мира × 12 |
| Драйверы: 37 стран × 12 идеологий × до 3 драйверов | около 1 300 операций |
| Партии: 37 стран × 6 партий × 12 экспонент | около 2 700 экспонент |
| Жизнь партий: около 9 стран × 12 идеологий × шаблоны | около 1 000 операций |
| Выборы | около 65 в год, меньше 0,2 в день |
| Реакции на хронику | один поиск в словаре на публичную строку |

Оценка — около 0,08 мс в день. Бюджет — ≤ 0,15 мс на ядре ПК и ≤ 0,4 мс на S22, строка Parties
в профиле дня в режиме телефона (`tmp_logs/perf-*-dayprof.log`).

Память: `PoliticalMood.Shares` создаёт массив и сортирует его при каждом вызове (`:172-179`),
поэтому проход берёт новые `SharesInto(Span<float>)` и `RegionSharesInto`. Временные массивы
— поле потока (`[ThreadStatic]`), без LINQ и `ToArray`. Постоянный мусор — меньше 1 КБ в день;
строки создаются только при основании партии, а это несколько раз в месяц на весь мир.

### I.9 Тесты и замеры разнообразия

1. **Инварианты** (`FormableTests`, каждый день двухлетнего прогона; часть из них — в пробе
   `ExportVerification`):
   - `Σ P = 1 ± 1e-4`, каждая `P` не ниже порога; `Σ S + Unrepresented = 1`;
   - партий не больше `max_parties`; правящая партия ровно одна; подпольная и запрещённая партии
     не побеждают; крыльев нет вне `single`;
   - `Nation.Ideology == GoverningIdeology`;
   - статическая проверка: в `Scripts/` нет `.Ideology =` и `.Government =` вне `SetRegime` и
     трёх загрузчиков.
2. **Детерминизм и миграция:**
   - одно зерно дважды даёт один отпечаток на день 730; сохранение и загрузка на день 180 дают
     тот же отпечаток на день 730;
   - `FormableTests --replay-save` на трёх старых сохранениях даёт `REPLAY_OK` до и после
     каждого шага;
   - в первую неделю после миграции каждая доля отличается от старого `Shares` не больше чем на
     0,02.
3. **Метаморфные проверки** против контрольного прогона с тем же зерном:
   - безработица +10 п. п. поднимает левые идеологии (экономическая ось < 0);
   - проигранная война поднимает национализм;
   - инфляционный шок в одной стране поднимает идеологии, у которых она в драйверах, и только в
     этой стране;
   - запрет снижает организацию партии и поднимает давление на режим;
   - иностранная поддержка поднимает поддержанную партию (шаг 10);
   - учредительные выборы временного правительства ставят форму правления по платформе
     победителя.
4. **Моды:** новая идеология и новая форма правления без шаблонов получают партию за пять лет;
   идеология, убранная из каталога, переставляется по id без исключений.
5. **Паритет:**
   - одна и та же команда от игрока и от компьютера даёт побайтно одинаковое состояние: отказ,
     цена и результат;
   - пассивные правила: бездействующая страна игрока и та же страна под компьютером с
     выключенным `PartyPolicy` дают один отпечаток. Сравнение ограничено пассивными правилами:
     когда компьютер выдаёт команды, отпечатки законно расходятся.
6. **Разнообразие:** `SimBench --parties`, 10 лет, 5 зёрен, срез раз в 90 дней. Печатаются
   распределения, а не средние.

   | Мера | Полоса |
   |---|---|
   | Число действующих партий `1 / Σ S²` в системах `multi` | 2,5–5 |
   | То же в `single` (с крыльями) | 1–1,6 |
   | Выборы, на которых меняется крупнейшая партия | 25–55% |
   | Победы правящей партии | 50–70% |
   | Смены курса правительства на страну `multi` за 10 лет | медиана 2–3, стран без смен < 15% |
   | Основания, расколы, слияния, роспуски | каждого вида > 0 в год, ни один вид > 50% событий |
   | Энтропия правящих идеологий мира в 10-й год | ≥ 80% от года 0 |
   | Смены формы правления | 3–20 за 10 лет; каждая причина (выборы, реформа, переворот, переход) хотя бы раз |
   | Корреляция популярности идеологии с её драйверами по странам | r > 0,3 |
   | Правящие партии в спаде против остальных | проигрывают чаще (знаковый тест) |
   | Гистограмма исходов каждой команды | команда с одним столбцом помечается |

   - **Абляция:** прогон с `--define PartyMaximum=1 PopularityResponseDays=1e9` должен сдвинуть
     каждую меру. Мера, одинаковая по зёрнам и в абляции, считается проваленной: это механика с
     одним исходом.
   - **Соседние системы:** `SimBench --kin` и `--wars` до и после шага 6. Если разрывов союзов
     стало больше чем на 50%, выпуск останавливается. Мандатов мира в парламентах не должно стать
     меньше, чем в контроле, больше чем на 20%.
   - **Радикализация:** `SimBench --soak` до и после переключателя `MandateFromPopularity`.
7. **Скорость:** медиана строки Parties ≤ 0,15 мс на ПК и ≤ 0,4 мс на S22; за 30 дней мусор меньше
   1 КБ в день.
8. **Интерфейс:** проход по размерам при 600 × 1080; `ui_census` в покое без изменений, в
   открытом досье — не больше +1 кнопки на вкладку.

### I.10 Ответы на риски судей

| Риск | Ответ | Где |
|---|---|---|
| Игрок свободно меняет строй, компьютер — нет | Кнопка подчиняется правилам компьютера: смена курса на соседнюю идеологию и реформа с `amend_share` | I.3.5, IV.2 |
| Снятие исключений для игрока противоречит намеренному комментарию в `GovernanceEvents.cs:236` | Настройка кампании `PoliticsStrikesPlayers`, как `CivilWarStrikesPlayers`; решение владельца — значение по умолчанию, а не ветка кода | 1.5, IV.1 |
| Массив в порядке каталога молча путается при смене модов | `Campaign.PartyIdeologyOrder` и перестановка по id при загрузке | I.2 |
| Пацифистская доля из мест замирает между выборами | Цель — максимум из сегодняшней цели от усталости и доли мест; движение раз в 30 дней сохраняется | I.3.4 |
| Смена курса после выборов дёргает ~20 читателей расстояния | Курс по местам коалиции с запасом 0,1, только при сборке правительства; `SettledDistance` на 365 дней для разрывов; замеры `--kin` и `--wars` | I.3.4, I.3.5, I.9 |
| Новые идеологии и третья ось меняют настроение всех стран и требуют пересборки ядра | В 0.10.0.5 их нет | 0, IV.4 |
| Драйверы читают значения, которых нет | Адаптеры в `ScriptedTriggers`; неизвестное имя — ошибка загрузки | I.3.1 |
| Миграция даёт скачок | Старт от `Shares`, проверка 0,02 за первую неделю, `--replay-save` | I.7, I.9 |
| `Shares` создаёт мусор; реакции на хронику дорогие | `SharesInto` и временные массивы потока; один поиск в словаре на строку | I.3.1, I.8 |
| Реальные названия партий | Имена из образцов; реальные партии остаются движениями и связываются по id; им недоступны иностранные программы | I.5, IV.3 |
| `term_days` дублирует должности в `common/rulers` | Срок не добавляется в формы правления | I.3.4 |
| Давление на режим не читается переходами и переворотами | Явные условия `regime_pressure_above`, `regime_support_below` в их разборщиках | I.3.7 |
| «Легитимности» у страны нет | Не используется; хунта работает через давление и решение | I.3.6 |
| Один проход или внутри настроения | Свой проход `Parties` сразу за `PoliticalMood` | 1.4 |
| Тест «бездействующий игрок = компьютер» не выполним при командах компьютера | Ограничен пассивными правилами | I.9 |

---

## Часть II. Иностранное влияние

### II.1 Что видит и делает игрок

Сейчас миссии, общественные кампании, разведсети и тайные операции уже действуют как влияние,
но направленное присутствие одной страны в другой нигде не хранится. Общественную кампанию
может начать только игрок.

| Причина | Что видно | Следствие | Что может игрок |
|---|---|---|---|
| Торговля, миссия, помощь, сюзеренитет, организации, общая культура, программы | Ставка влияния каждой державы в стране, порог, недельный прирост, причины | Мнение, вес просьб, политическая ветка подчинения, сдвиг идеологий и партий, поддержка переворота, желание свободы подданного | Начать и остановить программу, потратить влияние на просьбу, ограничить чужие программы, вести контрпропаганду, принять закон |

Что видно:

- **Досье чужой страны → «Дипломатия» → двусторонняя карточка.** Блок «Влияние»: три
  крупнейшие ставки полосами с отметками 15, 35 и 60; «Твоё влияние: 42 (+1,3 в неделю)» и
  причины, как у мнения; твои программы с ценой в неделю. Кнопка «Начать программу» открывает
  существующий список действий (`ShellCountryDiplomacyActions`). Рядом со значком посольства
  (`ShellCountryDiplomacyView.cs:514`) — значки «Сфера: …» и «Вес».
- **Своё досье → «Дипломатия».** Список «Чужое влияние у тебя» с действиями «Ограничить» и
  «Контрпропаганда».
- **Кто влияет на третьи страны**, видно только при сети разведки там не слабее
  `IntelInspectStrength`. Свою ставку игрок видит всегда.
- **Досье → «Общество».** У партии доля иностранной поддержки (диапазоном без разведки).
- **Карта.** Дипломатический режим (клавиша X, `91_controls_hotkeys.json:67`) получает второе
  состояние «Сферы»: повторное нажатие X переключает его. На телефоне переключатель стоит в
  легенде этого режима.
- **Предупреждения и хроника:** раскрыта программа, кто-то получил «Вес» в твоей стране,
  соперник обогнал тебя.

### II.2 Модель

Хранилище одно — у цели (из проекта «mechanics»):

```csharp
public sealed class SwayStake
{
    public int Actor;
    public float Stake;              // 0..100
    public float Passive;            // пассивный уровень, пересчёт раз в месяц, не больше 25
    public float WeeklyDelta;        // для интерфейса
    public int Programmes;           // битовая маска видов программ, индексы назначаются при загрузке
    public int ProgrammesSinceDay;
    public byte InvestmentWeeksLeft;
    public string BackedPartyId = "";
    public byte Tier;                // 0 нет, 1 «Присутствие», 2 «Вес», 3 «Сфера»
    public float AidRecent;          // помощь за год как доля ВВП цели
    public int SinceDay, LastPaidDay = -1;
    public byte UnpaidWeeks;
    public int BlockedUntilDay = -1;     // после ограничения
    public int CounteredUntilDay = -1;   // цель ведёт контрпропаганду
    public int BacklashUntilDay = -1;    // после раскрытия
}
```

- `Nation.SwayStakes`: `List<SwayStake>`, не больше 6 записей, по возрастанию `Actor`.
- Сколько программ ведёт страна, считает кэш `ForeignSway.ProgrammeCount(actor)` в
  `ConditionalWeakTable`, как `DiplomaticOutreach.MissionCensus` (`S/DiplomaticOutreach.cs:74`).
  Кэш строится при загрузке и обновляется командами. Второго хранилища у действующей страны нет.
- `DiplomaticRelation.SwayOpinion` (`float`) — слагаемое мнения пары, пишется проходом влияния.
- `float[] SwayPull` на цель длиной N идеологий — толчок для партий. Не сохраняется: проход
  влияния считает его в день цели, а партии той же страны читают его в тот же день. Для 260
  стран это около 12 КБ.
- `Campaign.SwayVersion` — версия данных влияния для миграции.

### II.3 Правила и формулы

#### II.3.1 Недельное обновление (в день цели)

Для каждой ставки `a` в стране `t`:

```
gain_a    = Σ_{k ∈ программы a} growth_k · eff_a            (+ доля вложения, если идёт)
eff_a     = aff_a · (1 − R_t) · (1 − S_a / 100) · crowd_t · damp_a
aff_a     = 0.6 + 0.8 · (1 − IdeologicalDistance(t, a))     // от 0.6 до 1.4
R_t       = clamp(0.15 + 0.4 · max(0, Authority_t) + 0.3 · (1 − sway_openness_t)
                  + laws_t + 0.3 · CI_t, 0, 0.8)
crowd_t   = min(1, 100 / Σ_b S_b)
damp_a    = 0.85, если у другой державы здесь «Сфера», иначе 1
decay_a   = SwayDecay · max(0, S_a − Passive_a) · (2, если цель ведёт контрпропаганду против a)
pull_a    = 0.1 · max(0, Passive_a − S_a)                   // без программ ставка подходит к пассивной
erosion_a = SwayErosion · Σ_{b ≠ a} gain_b · S_a / Σ_{c ≠ b} S_c
S_a       ← clamp(S_a + gain_a + pull_a − decay_a − erosion_a, 0, 100)
```

- `SwayDecay` = 0,02 в неделю, `SwayErosion` = 0,25: программа забирает четверть своего прироста
  у соперников пропорционально их ставкам. Ставки делят одну страну, а не складываются.
- `CI_t` — `IntelNetworks.CounterIntelligence(c, t)` (`S/IntelNetworks.cs:65`). Она обходит идущие
  войны, поэтому считается один раз на цель за обзор.
- `laws_t` — сумма модификаторов законов цели (II.3.8).
- Для ориентира: одна программа «Культура и медиа» в стране с `R` = 0,3 и пассивной ставкой 10
  выводит ставку примерно на 30, три программы — примерно на 46. Порог «Сфера» требует ещё
  вложений, пассивной базы и открытой страны.

Стоки сверх убывания:

| Событие | Что со ставкой |
|---|---|
| Война между `a` и `t` | один раз ×0,5, программы заканчиваются, роста нет до мира |
| Мнение пары ниже −50 | роста нет |
| Раскрыта тайная программа | ×0,6 (открытая — ×0,85), программа заканчивается |
| Цель ограничила программы `a` | ×0,7 |
| Власть у цели перешла от партии, которую поддерживал `a` | ×0,7 |

#### II.3.2 Пассивная база (раз в месяц)

Пассивная ставка не больше 25: дальше нужны программы.

| Источник | Пассивная ставка |
|---|---|
| Торговое соглашение | +6 |
| Миссия (`MissionByA/B`, `S/DiplomaticOutreach.cs:37`) | +5 |
| Общая организация | +2 за каждую, не больше +6 |
| Сюзерен цели | +15 |
| Помощь за год | до +8: `8 · min(1, AidRecent / AidFullShare)`, `AidFullShare` = 0,005 |
| Спонсорство стороны прокси-войны в цели | +6 |
| Общая культура и вера (`StateIdentity.Affinity`, `S/StateIdentity.cs:369`) | до +5 |
| Уважение цели (`SocialMemory.Esteem(t, a)`, `S/SocialMemory.cs:151`) | до +5, только положительная часть |

Кандидаты берутся из записей `Nation.Relations` цели (`S/SimulationCore.cs:653`), у которых
есть торговое соглашение, миссия, помощь за последний год, сюзеренитет или спонсорство.
Организации, культура и уважение только добавляют к ставке таких кандидатов и сами ставку не
создают. Так обход остаётся по записям одной страны, а не по всем парам. Остаются шесть самых
больших ставок.

Помощь получает своё хранилище: `SendAidCommand` (`S/AgreementsCore.cs:701`) прибавляет
`сумма / ВВП цели` к `AidRecent` ставки дающего (создаёт ставку, если есть место, II.3.7). Раз
в месяц `AidRecent ×= 11/12`.

Ширину функций `StateIdentity.Affinity` и `SocialMemory.Esteem` нужно проверить на шаге 9 и
перевести в 0–1 по их действительному диапазону.

#### II.3.3 Программы

Цены в деньгах считаются от ВВП цели и расстояния:
`k_dist = 1 + DistancePriceFactor · min(1, расстояние между столицами / 8000 км)`,
`DistancePriceFactor` = 0,5. Держать малую соседнюю страну дёшево, большую и далёкую — дорого.
Деньги списываются раз в неделю; без денег программа замирает, через 4 неоплаченные недели
заканчивается.

| id | Название | Канал | Рост в неделю | Цена | Требует | Раскрытие в неделю | Сверх роста |
|---|---|---|---|---|---|---|---|
| `presence` | Культура и медиа | общество | 0,8 | 0,00002 · ВВП_t · k_dist, 0,05 ПО | нет войны | 0,001 | толчок `PublicImage`; сдвиг идеологий (II.4) |
| `investment` | Инвестиции и кредиты | элиты | +6 за 12 недель | разово 0,002 · ВВП_t · k_dist, половина идёт в казну цели | нет войны; торговое соглашение удваивает рост | 0 | +0,15 к экономической ветке подчинения |
| `advisers` | Советники и обучение | силовые | 0,6 | 0,00003 · ВВП_t · k_dist, 0,1 ПО | мнение ≥ +10 или союз | 0,001 | +0,01 в месяц к опыту армии цели, не выше 0,2; основа поддержки переворота |
| `party_support` | Поддержка партии | партия | 0,5 | 0,00005 · ВВП_t · k_dist, 0,1 ПО | ставка ≥ 15, легальная партия без связи с движением | 0,0005 | поддержка партии (II.4); правительство цели получает к тебе `backed_our_opposition`, если партия в оппозиции |
| `covert_funding` | Тайное финансирование | партия | 0,9 | как у поддержки партии | существующая тайная операция `opposition`, направленная на партию, в том числе подпольную | 0,006 · CI_t · (1 − сеть действующей страны в цели) | как у поддержки партии, но тайно |

- Сколько программ можно вести во всех странах вместе, зависит от ВВП действующей страны: от 1
  до 6 (таблица в данных).
- Каждая сфера, которую держит страна, удорожает все её программы на `SphereUpkeep` (15%) в
  политических очках. Чем больше сфер, тем дороже следующая.
- Программа продлевается сама, пока её не остановили: игроку не нужно нажимать каждую неделю.
- Общественные кампании (`cultural_exchange`, `public_dialogue`, `S/PublicOutreach.cs`) остаются
  разовыми (+4 и +6 к ставке) и получают вызов от компьютера (II.5).
- Еженедельных поставок оружия со складов нет: силовой канал — только советники. Разовые
  поставки остаются в `ArmsShipmentRequests`.

#### II.3.4 Пороги и что они дают

Порог берётся по самой большой ставке в стране. Он теряется на 5 пунктов ниже того, где был
получен, чтобы не мигать: «Присутствие» — 15 (теряется на 10), «Вес» — 35 (на 30), «Сфера» —
60 (на 55) и отрыв от следующей державы не меньше 20.

**«Присутствие» (15).**

- Слагаемое мнения. Мнение одно на пару (`DiplomaticRelation.Opinion`), поэтому слагаемое
  усредняет оба направления, как `SocialMemory.OpinionEffect`:
  `f(S) = clamp((S − 15) · 10 / 45, 0, 10)`, `SwayOpinion = (f(S_ab) + f(S_ba)) / 2`. Одностороннее
  присутствие даёт половину. Число пишется в `DiplomaticRelation.SwayOpinion` раз в неделю и
  входит в управляемый вход `BaseReasonSum` (`S/OpinionCore.cs:629`) и в `Explain` (`:394-430`)
  через одну общую функцию `ForeignSway.OpinionTerm(relation)`. Новой колонки в нативном
  `ScorePairs` нет, библиотеки для Windows и Android пересобирать не нужно.
- Ставка видна в досье и на карте.

**«Вес» (35).**

- Просьбы о союзе и соглашениях: `+S / 5` к оценке компьютера цели рядом со слагаемым идеологии
  (`AllianceCore.cs:369`) и в `AgreementsCore`.
- Политическая ветка подчинения (`S/SubmissionCore.cs:316-331`): готовность
  `+min(0.4, S / 150)`.
- Поддержка переворота становится возможной (II.3.6).
- Влияние можно тратить на просьбы (II.3.5).
- Цена войны (`AiJudgement`, `:520-575`): именованная часть `"sway_weight"` с весом
  `S / 100 · AiSwayWarCaution / 2`, когда держатель «Веса» думает о войне со страной, где у него
  «Вес». Компьютер предпочитает программу войне.

**«Сфера» (60, отрыв ≥ 20).**

- Рост всех остальных держав в этой стране ×0,85.
- Компьютер цели не вступает в союз с соперником держателя и охотнее вступает в организации, где
  держатель — лидер.
- Цена войны: часть `"sphere"` (`S / 100 · AiSwayWarCaution`), когда страна сферы думает о войне с
  держателем, и та же часть, когда держатель думает о войне со своей страной сферы. Если
  держатель всё же нападает, его ставка там ×0,5.
- Сфера никогда не даёт повода к войне и не втягивает держателя в чужие войны (IV.5).
- Политическая ветка подчинения стоит вдвое дешевле.

**Подданные.** В `SubjectCore.LibertyDesireOf` (`:533`) добавляется
`−SwayLibertyOverlord · S_сюзерена / 100 + SwayLibertyRival · Σ S_соперников / 100`
(0,15 и 0,10): влияние сюзерена снижает желание свободы, влияние соперников внутри подданного
его повышает.

#### II.3.5 Траты влияния на просьбы

Просьба стоит пунктов ставки. Пункты списываются только при согласии. Отказ стоит просящему
5 пунктов, ту же просьбу к той же стране можно повторить через 90 дней.

| Просьба | Порог | Цена |
|---|---|---|
| Вступить в союз или организацию | «Вес» | 15 |
| Голосовать в организации вместе с тобой год | «Вес» | 5 |
| Ограничить программы соперника | «Сфера» и ставка выше ставки соперника | 20 |
| Поддержать переворот | «Вес» и условия II.3.6 | 25 |

Компьютер цели оценивает просьбу своей обычной оценкой (союз — `AllianceCore`, организация —
`InternationalOrganizations`) с прибавкой `S / 5`. Просьба к игроку приходит как предложение в
очередь `DealOffers` (`S/DealNegotiations.cs:42`, новое поле `SwayAsk`), и игрок может
отказаться. Политическое подчинение страны игрока остаётся невозможным, как сейчас
(`SubmissionCore.cs:131`).

#### II.3.6 Раскрытие, обратный толчок и смена власти

**Раскрытие.** Раз в неделю для каждой программы `k`:
`Roll(seed, actor, target, day, 0x5B10 + k) < rate_k · law_mult_t`. Для тайного финансирования
`rate_k` уже включает `CI_t` и сеть действующей страны (таблица II.3.3). При раскрытии:

- программа заканчивается, ставка ×0,6 (тайная) или ×0,85 (открытая);
- цель получает к действующей стране `meddled_in_our_politics` (тайная, −30,
  `opinion_modifiers/20_submission.json:18`) или `sway_exposed` (открытая, −15);
- публичная строка хроники `sway_exposed`; через неё реагируют свидетели (`OpinionWitnesses`,
  `SocialMemory.Witness`) и курсы (`NationalCourses`);
- поддержанная партия теряет 20% поддержки (`Momentum −= 0.2 · S_p`);
- 26 недель обратного толчка: идеология действующей страны получает `−SwayBacklashPull` (0,003 в
  неделю), идеологии цели с `backlash_target: true` получают `+SwayBacklashPull`.

**Поддержка переворота.** `ForeignSway.CoupBacker(t)` возвращает державу, у которой «Вес» или
выше, идёт поддержка партии или тайное финансирование, поддержанная партия набирает от 25%, у
цели стабильность ниже 0,35 и цель не подданная. Тогда `Coups` прибавляет к готовности
переворота `CoupForeignBacking · S / 100` (0,3) и ставит платформу и идеологию этой партии.
Пассивная ставка переворот не поддерживает никогда. При выключенной `PoliticsStrikesPlayers` в
стране игрока это правило не действует.

**Смена власти.** `SetRegime` вызывает `ForeignSway.OnRegimeChanged(t, old, new, cause, partyId)`:

- держатели поддержки новой правящей партии: ставка ×1,25 (не выше 100), цель получает к ним
  `helped_us_to_power` (+20, затухает 1825 дней);
- держатели поддержки прежней правящей партии: ставка ×0,7.

Строка хроники о смене власти называет поддержавших: «её поддерживали: …».

#### II.3.7 Крайние случаи

| Случай | Правило |
|---|---|
| Седьмая держава | Входит, только если есть ставка ниже `SwayEvictionFloor` (5), и занимает её место. Иначе команда отказывает: «В {0} уже шесть держав с влиянием выше 5» |
| Поддержанная партия слилась | Поддержка переходит к поглотившей партии |
| Поддержанная партия распущена | Программа заканчивается, строка хроники для действующей страны |
| Поддержанная партия раскололась | Поддержка остаётся у прежней партии |
| Поддержанную партию запретили | Открытая поддержка заканчивается, тайное финансирование продолжается |
| Партия связана с реальным движением | Цель поддержки быть не может ни для игрока, ни для компьютера |
| Цель стала подданной третьей страны | Ставки всех, кроме сюзерена, один раз ×0,5; поддержка переворота недоступна |
| Гражданская война или распад цели | Программы замирают без платы и роста, убывание идёт |
| Страна исчезла | Её ставки и ставки в ней удаляются |
| Нет денег | Программа замирает, через 4 недели заканчивается |

#### II.3.8 Ответные меры

Те же у игрока и компьютера:

- **«Ограничить программы страны X»** (`RestrictSwayCommand`, 25 ПО, нужно «Присутствие» X):
  программы X заканчиваются, ставка ×0,7, новые программы X запрещены на год, обе стороны
  получают `expelled_our_programmes` (−15), доход от вложений X прекращается.
- **«Контрпропаганда против X»** (`CounterCampaignSwayCommand`, 0,5 ПО в неделю): убывание
  ставки X удваивается, мера продлевается сама, пока её не отменили.
- **Законы**, новая категория «Иностранное влияние» (`scope: nation`), одна опция за раз:
  - `foreign_influence_open` — по умолчанию;
  - `media_ownership_limits` — рост «Культуры и медиа» ×0,5;
  - `foreign_agents_registry` — весь чужой рост ×0,6, раскрытие ×2; цену в одобрении задают
    существующие когорты (`LawApproval`).
- **Существующие законы о СМИ:** `media_directed` даёт росту «Культуры и медиа» ×0,3, `media_plural`
  — ×1,1. Отдельного закона о государственной монополии на СМИ нет: эту роль играет
  `media_directed`.
- **Контрразведка** — существующая (`CI_t` в `R_t`).
- **Кампания своей правящей партии** (I.4) уравновешивает чужой сдвиг.
- **Требование «Прекрати вмешательство»** в `UltimatumDemands` — последний, необязательный
  подшаг сборки.

### II.4 Шов с партиями

Влияние не пишет популярность и поддержку партий, партии не пишут влияние. Связь — два вызова
только для чтения:

```csharp
ReadOnlySpan<float> ForeignSway.IdeologyPull(Nation target);          // float[N], считается проходом влияния
float ForeignSway.PartyBacking(Nation target, Party party, out int actorId);   // 0..1
```

- **Сдвиг идеологий:**

  ```
  pull_i = Σ_a (S_a / 100) · SwayIdeologyPull · max(0, 1 − IdeologicalDistance(i, ideology_a) / 0.5)
           ± обратный толчок (II.3.6)
  ```

  Сумма берётся по ставкам с программой «Культура и медиа»; `SwayIdeologyPull` = 0,004.
  `IdeologicalDistance` получает перегрузку для двух `IdeologyDefinition`, сейчас она принимает
  только страны. При ставке 60 сдвиг к своей идеологии — 0,0024 в неделю, через несколько месяцев
  это около +5 п. п. к популярности.
- **Поддержка партии:** `b = (S_a / 100) · 0.8` при программе «Поддержка партии» или «Тайное
  финансирование» для этой партии.

Что делают партии:

- прибавляют `pull_i` к `F_i` с потолком `ForeignPullWeeklyCap` (0,015) на идеологию в неделю;
- берут `b` в притяжение (`BackingAppeal`) и в организацию (I.3.2);
- считают `ForeignSupport` партии: долю притяжения, созданную поддержкой,
  `S_p · BackingAppeal · b / (1 + BackingAppeal · b)`, с потолком `min(0.15, 0.5 · S_p)`.
  Потолок задан и в пунктах, и долей популярности партии: из-за рубежа нельзя создать больше
  15 п. п. и больше половины партии;
- показывают иностранную поддержку в карточке партии;
- проводят выборы и вызывают `SetRegime`.

Власть меняется только через существующие пути: выборы, `Coups`, переходы `GovernanceEvents`
(давление на режим включает подпольные партии с поддержкой) и политическую ветку подчинения.

Партии собираются раньше влияния (часть III), поэтому запасной путь через `PoliticalMood.Shares`
не нужен. С выключенными партиями сдвиг идеологий не действует; мнение, просьбы, подчинение и
переворот работают.

### II.5 Как компьютер пользуется теми же правилами

Все действия — команды `SwayCommand` с видами `Start`, `Stop`, `Ask`, `Restrict`, `Counter` и
одним `Refusal()`. Интерфейс игрока и `AiDiplomacy` выдают одни команды с одними проверками и
ценами.

Компьютер решает раз в месяц в свой день (`OnItsDay(id, 30)`) внутри `AiDiplomacy`, сразу после
выбора миссий (`S/AiDiplomacy.cs:222`). Кандидатов не больше 12, и все они берутся из готовых
списков, без обхода всех пар:

- соседи по суше;
- три крупнейших торговых партнёра;
- свои подданные;
- страны в «Сфере» соперников;
- свои страны с «Весом», где соперник растёт быстрее 1 пункта в неделю;
- соседи с той же идеологией и меньшим ВВП.

Оценка:

```
score  = value · aff · afford − risk
value  = sway_appetite · (1 сосед | 1.5 подданный | 1.2 страна сферы соперника) · (1 + доля торговли)
aff    = 0.6 + 0.8 · (1 − IdeologicalDistance)
afford = max(0, 1 − цена / (SwayBudgetShare · недельный доход))
risk   = rate_k · CI_t · sway_caution
```

- Если оценка выше `SwayAiStartScore` и есть свободное место, компьютер начинает лучшую
  программу в лучшей стране. Программу, которая полгода держит ставку ниже 15 или стала не по
  карману, он останавливает.
- Нет места или денег на программу — проводит общественную кампанию
  (`StartPublicOutreachCommand`, `S/PublicOutreach.cs:191`). Так закрывается разрыв, при котором
  кампании начинал только игрок.
- Ставка от 30 у державы с мнением ниже 0 или у соперника — контрпропаганда; от 50 при
  `sway_vigilance ≥ 1` — ограничение. Закон `foreign_agents_registry` компьютер принимает через
  обычную оценку законов, если две враждебные ставки выше 35 и `sway_openness` его формы правления
  не больше 0,6.
- Влияние тратится на просьбу, когда порог даёт то, чего компьютер уже добивается: союз по оценке
  `AllianceCore` или подчинение по оценке `SubmissionSystem` (`SubmissionCore.cs:441`).
- Броски — `Escalation.Roll`, никогда `campaign.Random`.
- Характер: в `ai_strategy/01_characters.json` у каждого профиля поля `sway_appetite` и
  `sway_vigilance` (по умолчанию 1).
- Страна игрока — такая же цель, как любая: её можно поддерживать, двигать её партии, просить её
  через предложения.

### II.6 Файлы данных

**`game/common/defines/110_foreign_sway.json`** — скаляры.

```json
{
  "SwayDecay": 0.02,
  "SwayErosion": 0.25,
  "SwaySphereDamping": 0.85,
  "SphereUpkeep": 0.15,
  "SwayPresenceAt": 15, "SwayWeightAt": 35, "SwaySphereAt": 60,
  "SwaySphereLead": 20, "SwayHysteresis": 5,
  "SwayPassiveCap": 25,
  "SwayEvictionFloor": 5,
  "AidFullShare": 0.005,
  "DistancePriceFactor": 0.5,
  "SwayIdeologyPull": 0.004,
  "SwayBacklashPull": 0.003, "SwayBacklashWeeks": 26,
  "CoupForeignBacking": 0.3,
  "SwayLibertyOverlord": 0.15, "SwayLibertyRival": 0.10,
  "AiSwayWarCaution": 0.4,
  "SwayAiStartScore": 0.35,
  "SwayBudgetShare": 0.03,
  "AskRefusalCost": 5, "AskRetryDays": 90
}
```

**`game/common/foreign_sway/00_passive_sources.json`** — пассивная база и места для программ.

```jsonc
{
  "passive": {
    "trade_agreement": 6, "mission": 5, "organisation_each": 2, "organisation_cap": 6,
    "overlord": 15, "aid_full": 8, "proxy_sponsor": 6, "identity_max": 5, "esteem_max": 5
  },
  // ВВП действующей страны в млрд → сколько программ она ведёт во всех странах вместе
  "slots_by_gdp": [ [0, 1], [50, 2], [200, 3], [800, 4], [2000, 5], [8000, 6] ]
}
```

**`game/common/foreign_sway/10_programmes.json`** — виды программ.

```jsonc
{
  "presence": {
    "name": "Culture and media",
    "reach": "public",
    "growth": 0.8,
    "gdp_cost_share": 0.00002,
    "political_points": 0.05,
    "exposure": 0.001,
    "requires": { "not_at_war": true },
    "ideology_pull": true,
    "public_image_impulse": 0.05
  },
  "covert_funding": {
    "name": "Covert funding",
    "reach": "party",
    "growth": 0.9,
    "gdp_cost_share": 0.00005,
    "political_points": 0.1,
    "exposure": 0.006,
    "covert": true,
    "requires": { "min_stake": 15, "covert_operation": "opposition" }
  }
}
```

**`game/common/foreign_sway/20_asks.json`** — просьбы.

```jsonc
{
  "join_alliance": { "tier": "weight", "cost": 15 },
  "join_organisation": { "tier": "weight", "cost": 15 },
  "vote_with_us": { "tier": "weight", "cost": 5, "days": 365 },
  "restrict_rival": { "tier": "sphere", "cost": 20, "must_lead_rival": true },
  "back_coup": { "tier": "weight", "cost": 25 }
}
```

**`game/common/governments/00_governments.json`** — поле `sway_openness` (I.5): республики и
федерации 1,0; конституционная монархия 0,9; временное правительство 0,8; технократия 0,6;
абсолютная монархия, теократия и однопартийное государство 0,35; хунта 0,4.

**`game/common/laws/60_foreign_influence.json`**

```jsonc
{
  "foreign_influence_open": { "name": "Open to foreign programmes", "category": "Foreign influence",
    "scope": "nation", "default": true, "icon": "decisions", "modifiers": {} },
  "media_ownership_limits": { "name": "Media ownership limits", "category": "Foreign influence",
    "scope": "nation", "icon": "decisions", "modifiers": { "sway_presence_received": -0.5 } },
  "foreign_agents_registry": { "name": "Foreign agents registry", "category": "Foreign influence",
    "scope": "nation", "icon": "decisions",
    "modifiers": { "sway_growth_received": -0.4, "sway_exposure_received": 1.0 } }
}
```

Ключи модификаторов регистрируются в **`game/common/modifiers/49_foreign_sway.json`**. Законы
`media_directed` и `media_plural` (`laws/00_policies.json`) получают `sway_presence_received`
−0,7 и +0,1.

**`game/common/opinion_modifiers/42_foreign_sway.json`**

```jsonc
{
  "backed_our_opposition":   { "name": "Backed our opposition",   "opinion": -10, "days": 365,  "decays": true, "max_stacks": 1 },
  "expelled_our_programmes": { "name": "Expelled our programmes", "opinion": -15, "days": 730,  "decays": true, "max_stacks": 1 },
  "helped_us_to_power":      { "name": "Helped us to power",      "opinion":  20, "days": 1825, "decays": true, "max_stacks": 1 },
  "sway_exposed":            { "name": "Ran programmes behind our back", "opinion": -15, "days": 1095, "decays": true, "max_stacks": 2 }
}
```

`meddled_in_our_politics` берётся существующий.

**`game/common/news/00_news.json`** — `sway_exposed` 3 (тайная) и 2 (открытая, отдельный вид
`sway_exposed_public`), `sway_sphere_gained` 2, `sway_sphere_lost` 2, `sway_restricted` 2,
`sway_weight_gained` 1.

**`game/common/mechanics/00_mechanics.json`**

```jsonc
"foreign_sway": { "group": "diplomacy", "order": 45 }
```

**`game/common/ai_strategy/01_characters.json`** — в каждый профиль:

```jsonc
"default": { /* ... существующие поля ... */ "sway_appetite": 1.0, "sway_vigilance": 1.0 }
```

**Перевод** — строки RU на «ты», например: «Твоя программа в {0} раскрыта», «{0} получила вес в
твоей стране», «Твоё влияние: {0} ({1:+0.0;−0.0} в неделю)».

### II.7 Интерфейс

| Место | Что добавляется | Кнопок в покое |
|---|---|---|
| Досье чужой страны → «Дипломатия» | Блок «Влияние»: три ставки полосами с отметками 15/35/60, твоя ставка и прирост, причины, твои программы в раскрывающейся части | +1 («Начать программу») |
| Там же, значки | «Сфера: …», «Вес» рядом со значком посольства | 0 |
| Там же, причины мнения | Строка «Их присутствие у нас» | 0 |
| Своё досье → «Дипломатия» | «Чужое влияние у тебя»: держава, ставка, порог; действия в раскрывающейся части | 0 в свёрнутом виде |
| Досье → «Общество» | Доля иностранной поддержки у партии | 0 |
| «Законы» → «Внутренние» | Категория «Иностранное влияние» | — |
| Карта, дипломатический режим | Второе состояние «Сферы»: страна закрашена цветом державы с самой большой ставкой, насыщенность по ставке; ниже 15 — цвет бумаги; без линий между странами | 0, переключатель только в легенде режима |
| `SituationDesk` | Раскрыта твоя программа; кто-то получил «Вес» в твоей стране; соперник обогнал тебя | 0 |

Слой «Сферы» по правилу тихих слоёв карты не ярче политической карты и не режется по границам
провинций. Блок «Влияние» сворачивается в одну строку при ширине 600 px. Проверки — проход по
размерам при 600 × 1080 и `ui_census`.

### II.8 Миграция сохранений

- Новые публичные поля сохраняются сами; старое сохранение загружается с пустыми списками.
- При `Campaign.SwayVersion == 0` загрузка один раз заполняет пассивные ставки без бросков и без
  программ и ставит версию 1. Миссии, кампании и спонсорство уже входят в пассивную базу,
  переводить их отдельно не нужно.
- Тайные операции `opposition`, начатые до обновления, заканчиваются по-старому, финансированием
  движения. Новые операции финансируют партию.
- Программа, которой нет в данных (мод убран), снимается из маски с записью в диагностике.
- `CampaignFingerprint.Diplomacy` (около `:153`) получает `MixSway`: цели по id, в каждой ставки
  по id державы — ставка с округлением до 0,01, маска программ, хэш id поддержанной партии,
  порог. `SwayOpinion` входит в строку отношения.

### II.9 Стоимость в день

| Работа | В день |
|---|---|
| Недельное обновление: 37 целей × до 6 ставок × до 5 программ | около 1 100 операций |
| Сдвиг идеологий: 37 целей × до 6 ставок × 12 идеологий | около 2 700 операций |
| Пассивная база: около 9 целей × записи отношений | около 2 300 чтений |
| Компьютер: около 9 стран × 12 кандидатов | около 110 оценок |
| Контрразведка | один вызов на цель за обзор |
| Мнение | одно сложение на пару в существующем цикле `BaseReasonSum` |

Бюджет — ≤ 0,15 мс в день на ядре ПК и ≤ 0,5 мс на S22. Постоянного мусора нет: индексы
программ назначаются при загрузке, списки создаются с ёмкостью 6, временные массивы — поле
потока. `Coups` и `ElectoralPolitics` сейчас создают мусор через `ToArray` и LINQ, новый код так
не пишется. Отсутствие мусора проверяет тест скорости.

### II.10 Тесты и замеры разнообразия

1. **FormableTests:**
   - один `Refusal` для игрока и компьютера, команды дают побайтно одинаковое состояние;
   - формулы цены, убывание к пассивной ставке, запас порогов, потолки и вытеснение;
   - каждый закон ответных мер; раскрытие даёт обратный толчок;
   - действие каждого порога: например, готовность к политическому подчинению растёт;
   - `Explain` равен пакетному расчёту на 50 случайных парах;
   - шов: `F_i` не больше 0,015 в неделю, `ForeignSupport` не больше `min(0.15, 0.5 · S_p)`;
   - седьмая держава, слияние и роспуск поддержанной партии, подданство, гражданская война.
2. **Детерминизм:** одно зерно — один отпечаток; сохранение и загрузка посреди программы дают тот
   же результат, что прогон без перерыва; `FormableTests --replay-save` на трёх старых
   сохранениях.
3. **Разнообразие:** `SimBench --sway`, 10 лет, 5 зёрен, срез раз в 90 дней.

   | Мера | Полоса |
   |---|---|
   | Доля всех пунктов у двух крупнейших держав | < 50% |
   | Доля всех сфер у одной державы | ≤ 25% |
   | Держав хотя бы с одной сферой | 6–15 |
   | Стран, где выше «Присутствия» две державы и больше | ≥ 25% |
   | Стран без «Веса» у кого-либо | 30–60% |
   | Сфер, сменивших держателя за 10 лет | ≥ 10% |
   | Смен власти с иностранной поддержкой | 5–20% всех смен |
   | Раскрытий в год | 5–30 |
   | Компьютерных стран с ВВП ниже медианы, ведущих хотя бы одну программу | ≥ 30% |
   | Доля каждого вида программ | ≥ 5%, самого частого < 45% |
   | Ограничений программ в год | ≥ 1 |
   | Стран, принявших закон о реестре | больше 0 |
   | Вступлений в союз или организацию по просьбе | больше 0 в каждом зерне |
   | Компьютер на месте игрока | те же распределения |

   Настройка — `dof-balance-ab` по `SwayDecay`, `SwaySphereDamping`, `SwayErosion` и
   `ForeignPullWeeklyCap`.
4. **Скорость:** медиана строки ForeignSway ≤ 0,15 мс на ПК и ≤ 0,5 мс на S22; рост мусора за 30
   дней не больше нескольких килобайт.
5. **Интерфейс:** `ui_census` — не больше +1 кнопки на вкладку досье; проход по размерам при
   600 × 1080; снимок карты в режиме «Сферы» рядом с политической картой.

### II.11 Ответы на риски судей

| Риск | Ответ | Где |
|---|---|---|
| Новое слагаемое мнения требует колонки в нативном ядре | Слагаемое входит в управляемый `BaseReasonSum`, общая функция с `Explain` | II.3.4 |
| Мнение одно на пару, а влияние направленное | Среднее двух направлений, как `SocialMemory.OpinionEffect` | II.3.4 |
| До партий запасной путь через `Shares` не действует на выборы игрока | Партии собираются раньше влияния, запасного пути нет | II.4, III |
| Снятие исключения в `GovernanceEvents.cs:236` | Настройка `PoliticsStrikesPlayers`; давление на игрока идёт через выборы, где у него есть отказ от результата | 1.5, IV.1 |
| `SubmissionCore.Offer` не спрашивает игрока | Просьбы к игроку — через `DealOffers`; политическое подчинение игрока остаётся невозможным | II.3.5 |
| ~20 прямых записей строя | `SetRegime` — первый шаг сборки; отметка «режим замечен» не нужна; прямую запись мнения при тайном перевороте заменяет причина мнения | 1.2, I.3.5 |
| Снежный ком у трёх держав | Теснота, перетягивание, подавление сферы 0,85 вместо 0,75, плата за каждую сферу, цена от ВВП и расстояния, убывание, места; полосы «2 державы < 50%», «одна держава ≤ 25% сфер», «смена держателя ≥ 10%» | II.3, II.10 |
| У помощи нет хранимой суммы | `AidRecent` в ставке, пишет `SendAidCommand` | II.3.2 |
| Седьмая держава, исчезнувшая партия, подданство, гражданская война | Таблица крайних случаев | II.3.7 |
| Реальные партии-движения как цели поддержки | Партия, связанная с движением, целью быть не может | II.3.7, IV.3 |
| `CounterIntelligence` обходит войны при каждом вызове | Один вызов на цель за обзор | II.3.1, II.9 |
| Перегрузка интерфейса и яркий слой карты | Блоки сворачиваются, +1 кнопка на вкладку, слой тише политической карты, второе состояние существующего режима вместо нового | II.7 |
| `WarRestraint` — число формы правления, а не пары | Именованные части `"sphere"` и `"sway_weight"` в цене войны `AiJudgement` | II.3.4 |
| Цена и от ВВП действующей страны, и от ВВП цели | Только ВВП цели и расстояние | II.3.3 |
| `GroupLeans` не мера близости двух стран, `PublicImage culture:ID` тоже | `StateIdentity.Affinity` и `SocialMemory.Esteem` | II.3.2 |
| Два хранилища расходятся | Одно хранилище у цели и кэш числа программ | II.2 |
| `IdeologyPull` требует близости идеологий, а `Affinity` принимает страны | Перегрузка `IdeologicalDistance` для двух определений идеологий | II.4 |
| Постоянные 0,25, 0,8, 2% и 25% в коде | Всё в `110_foreign_sway.json` | II.6 |

### II.12 Подчинение и земли через влияние (добавлено 7 декабря 2026 года)

**Слова владельца:** «надо ещё как-то реализовать, чтобы можно было прямо через это ПОДЧИНЯТЬ, делать страны зависимыми, возможно какие-то земли получать, но тут надо прямо продумать».

Схема родилась в обсуждении с Gemini и сверена с тем, что уже есть в игре. Главное решение: подчинение и мирное получение земли никогда не происходят односторонним переключением. Это всегда просьба-ультиматум через сделку (`DealOffers` и `UltimatumDemands`). Отказаться всегда можно, и игроку, и компьютеру, но у отказа есть заранее известная цена. Так соблюдается равенство игрока и компьютера, и страну игрока никто не «удалит» всплывающим окном. Неприкосновенность игрока в `SubmissionCore` снимается только вместе с этим переводом на сделки и действует по мировой настройке «политика одинакова для всех».

**Поправка формулы.** Сейчас `+min(0.4, S/150)` упирается в 0,4 уже при S = 60, и рост ставки выше 60 готовность не меняет. Новая формула: `min(0.50, (S − 35) / 130)`. Она даёт 0 при «Весе», около 0,19 при «Сфере» и 0,5 при ставке 100.

#### Лестница зависимости

Состояния идут строго по порядку: независимая страна → сфера (S ≥ 60, отрыв ≥ 20) → подданный первой ступени → подданный второй ступени → союз. Всё остальное не отдельные состояния, а входы в расчёт:

- **Долговая зависимость.** `DebtLeverage = долг держателю / max(годовой доход, весь долг)`. Выше 0,25 она добавляет к равновесию ставки до +15, а к готовности подчинения до +0,25 (предел при 0,75).
- **Военная зависимость.** База держателя по аренде (`LandArrangements`) или поставки не меньше половины ввозимого оружия и субсидий дают +10 к ставке и +0,15 к готовности.
- **Клиентское правительство.** Это сфера плюс партия держателя у власти. Новый код не нужен. Даёт +0,25 к согласию на просьбы и голосование заодно. Пропадает, как только эта партия проигрывает выборы или переворот.
- **Первая ступень: протекторат, данник, ассоциированное государство.** Своя внутренняя политика, но внешняя замкнута, рынок и базы открыты. Путь — просьба «взять под защиту»: сфера, отрыв ≥ 20, готовность ≥ 1,0. При согласии ставка тратится на −35: неформальный рычаг превращается в договор.
- **Вторая ступень: сателлит, марионетка, вассал.** Режим и идеология заморожены, страна втягивается в войны сюзерена, желание свободы выше. Путей два:
  1. постепенное ужесточение: не меньше 5 лет на первой ступени, S ≥ 85, готовность ≥ 1,25, расход −50;
  2. после переворота: держатель со сферой поддержал удачный переворот или возвращение изгнанника. Новый режим сразу получает ультиматум «подписать договор о сателлите или остаться без денег и оружия посреди кризиса».

**Цена отказа** видна в окне сделки обеим сторонам заранее:
- держатель отзывает долги, срок которых наступил, и обрывает субсидии и оружие;
- если у держателя сфера и он спонсирует оппозицию или повстанцев, сразу бросается усиленный кубик переворота или восстания;
- держатель получает на 24 месяца повод «принудить к протекторату» с половинной дурной славой войны;
- ставка держателя падает на 20.

Платёжеспособная и устойчивая страна отказывается почти даром. Банкрот на грани переворота может посчитать согласие меньшим злом.

**Тормоза против злоупотреблений:**
- **Ёмкость влияния.** Она зависит от ранга державы и дипломатических технологий. Содержание стоит: сфера `1,0 · √(ВВП цели / медианный ВВП)`, первая ступень ×1,5, вторая ×2. При перерасходе рост всех наступательных ставок резко падает.
- **Тревога региона.** После мирного подчинения соседи в том же стратегическом регионе на 10 лет получают −0,35 к готовности подчиниться этому держателю, а его соперники — +30 % к росту ставок там.
- **Темп.** От 0 до 60 ставка растёт 60–75 месяцев, рычаги долга и партии — ещё 24–36 месяцев. Первая держава мира держит 6–8 сфер и подданных одновременно и мирно подчиняет одну малую страну за 7–10 лет. В холодную войну, сжигая перевороты и тревогу региона, выходит две-три за 20 лет.

#### Земля без войны: три пути

Кондоминиум не делаем: двойное владение провинцией ломает поиск пути, налоги, оккупацию и восстания. Аренду с выкупом, продажу пограничья и договорные порты сводим в один путь. Остаются три:

1. **Продажа и аренда под залог** (Аляска, Гадсден, Гонконг, Хамбантота). Строится на `LandArrangements` и сделках «деньги за условия».
   - Сфера или протекторат снимает требование мнения 25 для аренды.
   - В мирной сделке передать регион можно только в трёх случаях: колония не на родине, анклав или береговая и пограничная провинция из одного региона, регион, который покупатель арендует 10 лет и дольше.
   - Залог: если заём держателя обеспечен арендой порта и должник не платит 8 недель плюс льготный срок, аренда становится владением в эпохи с `annex_infamy_mult` ≤ 1,5 (договорной порт XIX века). В позднейшие эпохи она продлевается на 99 лет без платы (порт долговой ловушки 2024 года).
   - Добровольная продажа без давления (мнение ≥ 25, S < 35) дурной славы не стоит. Под давлением или за долги она стоит `0,5 × база × норма эпохи`.
2. **Спонсированное отделение, потом «просьба войти» или марионетка** (Техас, Панама, Маньчжоу-го). Строится на спонсорстве повстанцев, сепаратистах, «просьбе войти» и сделках о признании границ.
   - Отделившаяся при поддержке держателя страна рождается со ставкой 80 к нему.
   - «Просьба войти» закрыта 36 месяцев: у страны-матери и соперников есть окно для ответа. Она требует общей родины или культуры, иначе остаётся только сателлит.
   - Присоединение без снятия претензии страны-матери на потерянную землю (сделкой о признании границы) помечается непризнанным. Оно стоит `0,8 × база × норма эпохи` и открывает соперникам санкции.
3. **Автономия и плебисцит в родственном регионе** (Саар против Крыма). Строится на `HeldRegions.VotingProvinces` и претензиях на родину.
   - Условия: сфера или подданство, большинство культуры держателя в регионе, просьба «плебисцит в регионе», расход ставки −40.
   - Добровольно, при мнении ≥ 40 и без ультиматума переворота или долга: передача признана, дурная слава ×0,15.
   - Под давлением: непризнана, дурная слава `1,0 × база × норма эпохи`. В 2024 году это ×6,5, то есть изгой, вечная претензия на потерянную землю и санкции непризнающих держав.

#### Эпохи из тех же правил

| Эпоха | Что даёт | Как сделано |
|---|---|---|
| 1619 | Династические союзы | Вид подданного `PersonalUnion` (1619–1815, только монархии) и сделка «королевский брак» (+0,25 к ставке в месяц обеим). Просьба «потребовать унию» открывается только при монархии с законностью < 25, то есть при кризисе наследования. Записи о людях и династиях берутся из персонажей. |
| XIX век | Неравные договоры | Строка протектората и просьба «аренда договорного порта»: одна береговая провинция, перевес силы и технологий ≥ 3:1, 1619–1919 годы. |
| Холодная война | Сателлиты | Без нового кода: дурная слава за захваты ×4 и выше при спонсорстве ×2. Прямые захваты невыгодны, сателлиты через партии и перевороты выгодны. |
| 2024 | Долговые порты и «миротворцы» | Без нового кода: дурная слава ×6,5. Держатели останавливаются на сфере, рычагах, 99-летней аренде и базе в непризнанном протекторате. |

#### Ответные ходы и компьютер

- **Иностранное раздражение.** Каждый пункт чужой ставки выше 35 и каждая просьба под давлением копят в стране цели раздражение, умноженное на норму национализма эпохи. Оно подтачивает законность марионеточного режима и рождает националистических повстанцев и контрперевороты: держать сателлит стоит денег и гарнизонов.
- **Просьба «пригласить противовес».** Любая независимая страна может послать её державе-сопернице. Соперник получает аренду базы или выкуп долга и +25 к ставке, а за это даёт гарантию. Отрыв в 20 пунктов, на котором держится сфера хищника, сразу ломается.
- **Компьютер считает так же, как игрок.** Держатель: доход + стратегическая ценность − дурная слава × норма эпохи × вес санкций − ожидаемые траты на гарнизон. Цель: потеря самостоятельности против цены отказа. Компьютер сам приглашает противовес, когда у соседа S ≥ 45 и готовность > 0,6.

#### Замеры разнообразия

Мало, чтобы механика просто срабатывала, нужен разброс исходов:

1. **Потолок снежного кома.** На 50-летнем прогоне с 1000+ странами три первые державы мирно подчиняют в среднем не больше 1,5 стран за десятилетие каждая. Число независимых стран от мирных механик падает меньше чем на 8 % за 50 лет.
2. **Сдвиг эпох.** 30-летние прогоны с 1620, 1870, 1960 и 2020 годов. Доли «мирно присоединённые провинции : новые сателлиты : аренды и сферы» монотонно смещаются от земель и уний к портам и протекторатам, потом к сателлитам, потом к арендам и сферам. Причина — только смена норм эпохи.
3. **Имперское несварение.** 30–45 % сателлитов, поставленных переворотом после 1900 года, за 15 лет свергают режим или стоят сюзерену дороже, чем приносят.
4. **Свобода выбора.** Просьбы о подчинении к платёжеспособным устойчивым странам (`DebtLeverage < 0,3`, стабильность > 50 %, без гражданской войны) не проходят ни разу. Малая страна, пригласившая противовес, остаётся независимой не меньше чем в 75 % прогонов.

#### Данные и неизбежный код

**Данные:**
- `common/influence_asks`: `Id`, `MinStake`, `RequiresSphere`, `StakeBurn`, `MinEra`, `MaxEra`, `RequiredGovFlags`, `ResultDealTerm` (`CreateSubject`, `LeaseRegion`, `TriggerRegionVote`), `BaseInfamy`, `EraNormKey`, `RefusalFlags` (`CallDebt`, `TriggerSponsoredCoup`, `GrantDiscountCB`).
- Новые поля у видов подданных: `CapacityUpkeepMult`, `LocksRulingFaction`, `BypassesLeaseOpinion`.
- Новые нормы эпохи: `SubjectCreationInfamy`, `NationalismBacklash`, `UnrecognizedTransferSanction`.

**Код** (четыре местных изменения):
1. мост «просьба — ультиматум — сделка» в `SubmissionCore` с исполнением `RefusalFlags` при отказе;
2. ежемесячный проход рычагов только по существующим рёбрам «кредитор — база» (не по всем парам стран);
3. содержание ёмкости влияния;
4. залог аренды и флаг непризнанной передачи в `LandArrangements`; флаг снимают сделки о признании границы.

Шаги сборки: идут вместе с P11–P12 (влияние). Тесты — четыре замера выше плюс равенство игрока и компьютера на каждую просьбу.

---

## Часть III. Порядок сборки

Каждый шаг собирается и проверяется отдельно: `Tools/dev.ps1 -All`, затем `Tools/build.ps1` →
`Tools/verify-build.ps1`, `FormableTests --replay-save` на трёх старых сохранениях, строка в
профиле дня. Каждый шаг можно выпустить сам по себе.

| Шаг | Что входит | Чем проверяется |
|---|---|---|
| 1. Одна функция смены строя | `SetRegime`, `RegimeCause`, перевод 19 писателей; поведение не меняется | Статическая проверка записей; отпечатки 5 зёрен на день 365 равны отпечаткам до шага; `REPLAY_OK` |
| 2. Детерминизм и мелкие исправления | `UltimatumDemands` ставит `PoliticsChangedDay`; `GovernanceEvents` на `Escalation.Roll`, `Recent` в `Campaign`; `helped_us_to_power` вместо прямой записи мнения | Новые эталонные отпечатки; разница `SimBench --soak` в отчёте |
| 3. Данные форм правления и идеологий | Новые поля со значениями, которые повторяют сегодняшние наборы; `Democracies` и `ParliamentaryPolitics.Eligible` читают данные; проверка имён драйверов при загрузке | Отпечатки равны шагу 2; мод-проба с формой правления без новых полей |
| 4. Популярность идеологий | `PartySystemState.Popularity`, драйверы, адаптеры `ScriptedTriggers`, толчки от хроники, `SharesInto`, `PartyIdeologyOrder`, проход `Parties`; полоса в «Обществе» | Инварианты; миграция в пределах 0,02; метаморфные проверки драйверов; строка Parties; проход по размерам |
| 5. Партии без новых выборов | Старт, притяжение, волны, организация, сплочённость, основание, раскол, слияние, роспуск, имена и шаблоны, причины и история; карточка «Политика»; полоса движения; `MandateFromPopularity` | Полосы жизни партий в `SimBench --parties`; инварианты; `--soak`; объём сохранения |
| 6. Выборы из партий | Голоса, места, коалиция по правилу компьютера, курс с запасом, `Transfer` с партией, парламент из мест с нижней границей усталости, опрос, `ElectionsUI`; `Alternate` не вызывается; `SettledDistance`; настройка `PoliticsStrikesPlayers` | Полосы выборов; `--kin`, `--wars`; мандаты мира; паритет пассивных правил |
| 7. Команды партий | Запрет, легализация, выбор коалиции игроком, досрочные выборы, кампания, смена курса, реформа, условия партнёров; `PartyPolicy`; группа «Партии» во вкладке «Правление»; кнопки `PoliticsUI` ведут на новые команды | Побайтный паритет команд; гистограмма исходов каждой команды; `ui_census` |
| 8. Формы правления по одной | 8a: крылья однопартийного государства и дрейф при наследовании по популярности; 8b: учредительные выборы временного правительства; 8c: решение хунты; 8d: условия давления в `GovernanceEvents` и `coups`, связь подполья с движениями | По подшагу: метаморфная проверка; полоса смен формы правления |
| 9. Влияние: состояние и пассивная база | `SwayStake`, пассивные источники, `AidRecent`, пороги, слагаемое мнения, блок «Влияние» только для чтения, значки, отпечаток, миграция, проход `ForeignSway` | `Explain` = пакетный расчёт на 50 парах; пассивные полосы `--sway`; скорость |
| 10. Программы | «Культура и медиа», «Инвестиции», «Советники», цены, места, теснота, перетягивание, плата за сферу; выбор компьютера с характерами; вызов общественных кампаний компьютером; «Начать программу» | Полосы снежного кома и видов программ; паритет; ноль мусора |
| 11. Шов с партиями | `IdeologyPull`, «Поддержка партии», «Тайное финансирование» (операция `opposition` на партию), `ForeignSupport`, раскрытие и обратный толчок, потолки, доля поддержки в карточке партии с порогом разведки | Потолки шва; метаморфная проверка поддержки; раскрытие → обратный толчок |
| 12. Действие порогов | Политическая ветка подчинения, просьбы (компьютер и `DealOffers` для игрока), части цены войны, желание свободы подданных, поддержка переворота, `OnRegimeChanged`, предупреждения | Тесты порогов; полоса смен власти с поддержкой; `--wars` |
| 13. Ответные меры | Ограничение, контрпропаганда, категория законов, модификаторы законов о СМИ, ответы компьютера, состояние «Сферы» на карте; последним — требование «Прекрати вмешательство» | Тесты законов; ограничений ≥ 1 в год; снимок карты по правилу тихих слоёв |

Шаги 9 и 10 не зависят от шагов 6–8 и могут идти параллельно с ними после шага 5. Шаг 11 требует
шагов 5 и 6.

В 0.10.0.5 не входят: новые идеологии и третья ось, референдумы, вето враждебной палаты,
особая роль партий при технократии, драйверы религиозности и беженцев, стартовые партии
2024 года.

---

## Часть IV. Вопросы владельцу

1. **Политика против игрока.** Касаются ли страны игрока по умолчанию переходы `GovernanceEvents`,
   дрейф идеологии при наследовании и переворот с иностранной поддержкой? Предлагается настройка
   кампании `PoliticsStrikesPlayers`, по умолчанию включённая, как у гражданских войн. Выборы и
   коалиции касаются игрока в любом случае.
2. **Свободная смена строя игроком.** Заменить её сменой курса на соседнюю идеологию (не дальше
   0,3, со сплочённостью и перерывом) и реформой строя, которой в многопартийной системе нужно
   66% мест? Предлагается заменить: иначе правящая партия и страна расходятся, и паритет не
   выполняется.
3. **Реальные партии.** Оставить только имена из образцов, а реальные партии, которые уже
   описаны движениями (Шотландия, Уэльс, Квебек, Бавария), связать с партиями по id без
   иностранной поддержки? Нужны ли в следующей версии стартовые партии 2024 года для крупных
   стран отдельными файлами истории?
4. **Каталог идеологий.** Подтвердить, что в 0.10.0.5 новых идеологий и третьей оси нет. Если
   «зелёные» и «региональные» нужны позже, их добавление потребует новой настройки порога мандата,
   а третья ось — пересборки нативного ядра для Windows и Android.
5. **Сфера и войны.** Сфера в этом проекте только сдерживает войны: она не даёт повода к войне и
   не учитывается, когда держатель решает, вступать ли в войну за страну сферы. Оставить так или
   разрешить держателю защищать страну сферы? Второй вариант втягивает крупные державы в чужие
   войны и расходится с правилом «сначала мир».

## Решения владельца, 7 декабря 2026

- Политика одинакова для страны игрока и компьютера. Смены власти, дрейф при наследовании и перевороты из-за рубежа случаются и со страной игрока. Идеологию и форму правления игрок меняет по правилам: через партии и реформу конституции, а не кнопкой. В настройках мира это можно отключить, по образцу `CivilWarStrikesPlayers`.
- Решено по умолчанию, владелец может поправить:
  - Имена партий генерируются, реальные партии включаются настройкой. Существующие движения связаны с партиями по id и закрыты для иностранного финансирования.
  - На шаге партий новых идеологий не добавляется: идеологии эпох приходят с системой эпох.
  - Сфера влияния только удерживает от войн и не втягивает в оборону.
- Выпуск — PortAlpha 0.10.1.5.
