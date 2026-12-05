# Deal or Force — PortAlpha 0.9.3.8

5 December 2026 · Windows x64 and Android · Godot 4.8 RC 1 (.NET 10)

**PortAlpha 0.9.3.8** (Android `versionCode` 25 → 26): the budget and production can now really be handed to the ministries, the key rate is shown once and as a rate, and the diplomatic inbox's rules no longer jump back to the top.

---

## The finance ministry

- **A delegated budget is run by the finance ministry, and it sets every line.** The staff used to do what the computer's governments do: touch taxes only when the treasury ran dry, and never touch health, roads, research, the payroll levy, royalties or state enterprise. Now, once a month, the ministry:
  - sets the army's budget by the situation: war, threat or peace;
  - aims the balance: a surplus while bills are owed or reserves are thin; the reserves past comfort spent over three years, or over two in a war; otherwise a balanced budget;
  - when money is short, raises the tax that costs least for what it brings in (the consumption tax before the income tax, the tax on firms last), then trims spending above its norms, then to its floors, and only then taxes past comfort. A country in unrest that can still pay its way is cut, not taxed;
  - when there is money, shares the surplus: a step towards the norms of welfare, health, schools, roads and research, then a step off the most damaging tax, and so on, while the month still closes.
- **A step at a time:** one line moves at most 1.5 points a month, and all of them together at most ten steps.
- **You can see what it did.** Under the switch on the budget screen, and on the new shell's economy page, it says what the ministry is aiming at and which lines it moved on its last month.
- **The first move at once:** hand the budget over and the ministry sets it there and then, not a month later.
- It does not touch the central bank or take decisions. Its norms and steps are defines (`StaffHealthTarget`, `StaffRateStep` and others).

## The industry ministry

- **Delegated production is run by the industry ministry, on the Production screen.** Once a month it:
  - converts civilian industry to arms by the situation: towards 40 % at war, 20 % under threat, 4 % at peace;
  - opens one priority line per pool for the good the country is most short of (military goods first at war or under threat), with only the units the pool's other goods can spare: their demand and exports with a tenth to spare, and never more than three fifths of the pool.
- **Why one line.** A unit without a line already works for every good of its pool, and a line takes units away from the other goods. Two lines in one pool would cut each other, so the ministry does not open them, and with nothing short it leaves every unit free.
- **The ministry's switch is now on the Production screen itself**, with what it found in each pool beside it.
- The screen's subtitle says that "free" units are not idle: they work for every good.
- **On a phone the Production screen scrolls under its header**, and the lines stack in that scroll at their full height. The screen used to run past the bottom of a phone and leave the lines a sliver, with the shortages below out of reach.
- An observer sees the lines of the country being watched, not their own.

## The key rate

- **"Policy interest rate" has left the spending list.** It was the same key rate as on the central bank card, written as a share of the neutral rate: "91.3 %" meant 3.65 % a year against a neutral 4 %. The rate is shown once, on the central bank card, as a rate per annum.
- **While the bank is independent, the budget cannot move it.** The spending slider used to move it, and a week later the bank put it back. To set it yourself, take the central bank under the government's control.
- "Balance to zero (spending)" no longer touches the rate.

## The diplomatic inbox

- **The standing answers list no longer jumps to the top** when you choose a rule: it stays where you scrolled it. The same goes for "Decided by rule".

## Code housekeeping

- The old treasury helper that sat beside the computer's month is gone, with four defines nothing read any more.
- The budget switch had two different descriptions (on the budget screen and in the staff panel); it has one now.

## Known

- The computer's governments still run their budgets and production the old way: the new ministries work for the player's country once the portfolio is handed over. The world is balanced on the old rules, and moving the whole world to the new ones is separate work.
