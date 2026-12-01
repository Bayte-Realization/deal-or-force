# Deal or Force 0.9.3.3: a game year on a phone in 43 seconds

2 December 2026

This release is mostly about speed. Deal or Force simulates every country in the same detail, and at speed 8 everybody paid for it: the phone ran hot and stuttered, the computer stood still for half of every second. We found where, and took it out.

![How much faster Deal or Force has become](devlog_0.9.3.3/01_summary_en.png)

## Android

| Galaxy S22, speed 8 | 0.8.8.6 | 0.9.3.3 | Difference |
|---|---:|---:|---:|
| First year of a new campaign | 170 s | **43 s** | 4 times as fast |
| Days in five minutes | 592 | **2,013** | 3.4 times as many |
| Loading to the country picker | 30.2 s | **11 s** | 2.7 times as fast |
| Frames over 100 ms a minute | 33.5 | **0.7** | 45 times fewer |
| Worst frame in five seconds (median) | 137 ms | **80 ms** | −42% |

![A game year on the phone](devlog_0.9.3.3/02_android_year_en.png)

![Android: loads faster and runs more evenly](devlog_0.9.3.3/03_android_smooth_en.png)

What was done:

- **CoreCLR instead of Mono.** On Android the game runs on the same .NET runtime as on a computer. This is the largest part of the gain.
- **Worker threads on the big cores.** Android kept them on the small ones, and every parallel pass waited for the slowest.
- **The simulation does not wait for the picture.** After every day the world's thread stood for up to 24 ms because of a counter that is always one snapshot behind.
- **The phone does not heat for nothing.** A map nobody touches is drawn 30 times a second: a hot S22 drops its processor to a third of its clock.
- **Flags are not asked back from the graphics card.** To paint a new country's army counter the game read its flag back from the card and waited for the card to finish its frame, up to 187 ms. The flag is now read from its file, and a thread of its own paints the counter.

## Computer

| i7-14700KF, RTX 3060, 1920×1080, speed 8 | 0.8.8.6 | 0.9.3.3 | Difference |
|---|---:|---:|---:|
| Days in two minutes | 1,154 | **1,912** | +66% |
| First year of a new campaign | 34 s | **24 s** | 1.4 times as fast |
| Worst frame in five seconds (median) | 78 ms | **41 ms** | −48% |
| Frames a second | 54 | **58.6** | limit 60 |
| Video memory | 4,412 MB | **1,914 MB** | 2.3 times less |
| The game's memory | 7,390 MB | **4,933 MB** | −33% |
| Graphics card a frame, view of Europe | 15.4 ms | **11.6 ms** | −25% |

![PC: days in two minutes](devlog_0.9.3.3/07_pc_days_en.png)

![PC: the longest frames](devlog_0.9.3.3/04_pc_stutter_en.png)

![PC: the graphics card](devlog_0.9.3.3/05_pc_gpu_en.png)

![PC: memory](devlog_0.9.3.3/06_pc_memory_en.png)

What was done:

- **The frame waits for the world, not the world for the frame.** When a frame needed data, the world's thread stopped and waited for the frame to come for it. Half of the time went there. The frame now waits 4 ms at most, and the world counts on.
- **Only what changed is updated.** One capital's move no longer makes every country's mark anew, and one division's step no longer lays out fifteen hundred counters.
- **Boundaries cost what can be seen of them.** At middle distance the map costs little more than half of what it did in the build of 30 November, with the same picture.
- **Vulkan instead of Direct3D 12.** The same picture takes half the video memory.

## What these numbers do not say

- **Close in, the map costs the graphics card slightly more:** 8.0 → 8.7 ms a frame. It is richer: relief, seasons, city lights.
- **The phone needs 8% more memory:** 1,626 MB against 1,502.
- **The worlds differ.** Every campaign has a history of its own, and a great war slows any world down. The first year is the surest thing to compare, while the worlds are still alike and the runs close together (41, 42 and 46 s against 161, 161, 165 and 194 s).
- **A rare long frame is left on the PC.** One run of three had a frame of half a second, and every run has one at its start.
- **Measured on one phone and one computer.** AMD and Intel graphics cards and phones weaker than the S22 were not measured.

## How it was measured

Phone: Samsung Galaxy S22 (Exynos 2200), a new watched campaign, the same view of the map, speed 8, five minutes. The phone cooled to 36.5 °C before every run. Runs were interleaved: four of the old version and three of the new, the same settings. The old version is the 0.8.8.6 build of 30 November, on Mono.

Computer: i7-14700KF, RTX 3060, 32 GB, Windows 11, 1920×1080. Three runs a version, interleaved, two minutes at speed 8. 0.8.8.6 draws through Direct3D 12, 0.9.3.3 through Vulkan: each as it ships.

The game's log (`logs/performance.log`) holds everything these charts are made of: frame times, garbage collections, busy cores, and what the world's thread waited for.

## What else is new

- **Three matters** under the date: what will cost most if left alone, and why.
- **A camera director** for the observer: the camera flies by itself to a war, a fallen capital, a new country.
- **"While you were not watching"**: a short account of a year gone by at high speed.
- **A film of the map**: a campaign's whole history as one clip, a GIF or frames.
- **Seasons, relief and city lights** on the map.
- **Twenty graphics presets** by device, from an old phone to a powerful computer.

The full list is in the [changelog](CHANGELOG_0.9.3.3_EN.md).
