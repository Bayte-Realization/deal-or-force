"""Sample device output, written after the real formats of Android 15 and of the game's own code
(format strings in Scripts/ui/DiagnosticsUI.cs, Scripts/Platform/BootCrashDiagnostics.cs). Every
number is made up; nothing here came from a phone."""

PKG = "com.bayterealization.dealorforce"
BLAST = f"SurfaceView[{PKG}/com.godot.game.GodotApp](BLAST)#3107"

SF_LIST_15 = f"""\
RequestedLayerState{{ActivityRecord{{8c1 u0 {PKG}/com.godot.game.GodotApp t911}}#3099 parentId=3001 z=0}}
RequestedLayerState{{{PKG}/com.godot.game.GodotApp#3101 parentId=3099 relativeParentId=4294967295 z=1}}
RequestedLayerState{{Bounds for - {PKG}/com.godot.game.GodotApp#3102 parentId=3101 z=0}}
RequestedLayerState{{SurfaceView[{PKG}/com.godot.game.GodotApp]#3105 parentId=3102 z=-2}}
RequestedLayerState{{Background for SurfaceView[{PKG}/com.godot.game.GodotApp]#3106 parentId=3105 z=-2147483648}}
RequestedLayerState{{{BLAST} parentId=3105 relativeParentId=4294967295 z=0 handle=0x7a}}
"""

SF_LIST_12 = f"""\
Background for SurfaceView[{PKG}/com.godot.game.GodotApp]#0
SurfaceView[{PKG}/com.godot.game.GodotApp]#0
SurfaceView[{PKG}/com.godot.game.GodotApp](BLAST)#0
{PKG}/com.godot.game.GodotApp#0
"""

# Three shown frames, one whose fence is still pending, one empty slot.
SF_LATENCY = """\
16666666
1000000000	1016000000	1010000000
1016666666	1032700000	1027000000
1033333333	1066000000	1050000000
1066666666	9223372036854775807	1067000000
0	0	0
"""

SF_LATENCY_NO_LAYER = "16666666\n"

FRAMETIMELINE = f"""\
Number of display frames : 2
Display Frame 0 [*]
Prediction State : Valid
Jank Type : None
Vsync Period: 16.666666
		    Start time		|    End time		|    Present time
Expected	|	     10.00	|	     12.00	|	     26.00
Actual		|	     10.10	|	     12.10	|	     26.20
    Layer - com.android.systemui/StatusBar#12
    Token: 41
    Present State : Presented
    Jank Type : None
    Actual		|	      1.00	|	      2.00	|	     26.20
    Layer - {BLAST} [*]
    Token: 42
    Is Buffer?: 1
    Present State : Presented
    Jank Type : App Deadline Missed
    \t\t    Start time		|    End time		|    Present time
    Expected	|	      5.00	|	     20.00	|	     26.00
    Actual		|	      5.20	|	     25.00	|	     43.10
Display Frame 1
    Layer - {BLAST}
    Token: 43
    Present State : Dropped
    Jank Type : Unknown jank
    Actual		|	       N/A	|	     30.00	|	       N/A
"""

MEMINFO = f"""\
Applications Memory Usage (in Kilobytes):
Uptime: 8812345 Realtime: 9912345

** MEMINFO in pid 21844 [{PKG}] **
                   Pss  Private  Private  SwapPss      Rss     Heap     Heap     Heap
                 Total    Dirty    Clean    Dirty    Total     Size    Alloc     Free
                ------   ------   ------   ------   ------   ------   ------   ------
  Native Heap   402118   402080        4     1200   404000   460000   398000    61000
  Dalvik Heap     5120     5000        0       10     9000     8000     4000     4000
   EGL mtrack    61440    61440        0        0    61440
    GL mtrack   310272   310272        0        0   310272
      Unknown   512340   512000        0      300   514000
        TOTAL  1381234  1370000     9000     1510  1500000   468000   402000    65000

 App Summary
                       Pss(KB)                        Rss(KB)
                        ------                         ------
           Java Heap:     5120                           9000
         Native Heap:   402080                         404000
                Code:    61000                         120000
               Stack:     1900                           1950
            Graphics:   371712                         371712
       Private Other:   530000
              System:     9422
             Unknown:                                  514000

           TOTAL PSS:  1381234            TOTAL RSS:  1500000       TOTAL SWAP PSS:     1510
"""

GPUMEM = """\
GPU memory Info:
Memory snapshot for GPU 0:
Global total: 734003200
Proc 1022 total: 88080384
Proc 21844 total: 402653184
"""

BATTERY_SAMSUNG = """\
Current Battery Service state:
  AC powered: false
  USB powered: true
  Wireless powered: false
  Dock powered: false
  Max charging current: 500000
  status: 2
  health: 2
  present: true
  level: 81
  scale: 100
  voltage: 4188
  temperature: 327
  technology: Li-ion
BatteryInfoBackUp
  mSavedBatteryMaxTemp: 431
  level: 12
  temperature: 999
"""

BATTERY_UNPLUGGED = """\
Current Battery Service state:
  AC powered: false
  USB powered: false
  Wireless powered: false
  level: 64
  temperature: 415
"""

THERMAL = """\
IsStatusOverride: false
ThermalEventListeners:
	callbacks: 2
	killed: false
ThermalStatusListeners:
	callbacks: 3
Thermal Status: 1
Cached temperatures:
	Temperature{mValue=30.0, mType=3, mName=SKIN, mStatus=0}
HAL Ready: true
HAL connection:
	ThermalHAL AIDL 3  connected: yes
Current temperatures from HAL:
	Temperature{mValue=38.4, mType=3, mName=SKIN, mStatus=1}
	Temperature{mValue=32.9, mType=2, mName=BAT, mStatus=0}
Current cooling devices from HAL:
	CoolingDevice{mValue=0, mType=2, mName=thermal-cpufreq-0}
Temperature static thresholds from HAL:
	TemperatureThreshold{mType=3, mName=SKIN, mHotThrottlingThresholds=[NaN, 37.0, NaN]}
"""

PACKAGE_DUMP = f"""\
Packages:
  Package [{PKG}] (1a2b3c):
    userId=10411
    versionCode=22 minSdk=24 targetSdk=36
    versionName=0.8.8.6
    flags=[ HAS_CODE ALLOW_CLEAR_USER_DATA LARGE_HEAP ]
    privateFlags=[ PRIVATE_FLAG_ACTIVITIES_RESIZE_MODE_RESIZEABLE ]
"""

PROC_STAT_A = """\
21844 (alforce:game) S 900 900 0 0 -1 1077952576 1 0 0 0 1000 200 0 0 10 -10 60 0 1 1 1
21901 (GLThread 91) R 900 900 0 0 -1 1077952576 1 0 0 0 5000 500 0 0 10 -10 60 0 1 1 1
21950 (.NET (TP) W)rk) S 900 900 0 0 -1 1077952576 1 0 0 0 300 20 0 0 10 -10 60 0 1 1 1
"""
PROC_STAT_B = """\
21844 (alforce:game) S 900 900 0 0 -1 1077952576 1 0 0 0 1050 210 0 0 10 -10 60 0 1 1 1
21901 (GLThread 91) R 900 900 0 0 -1 1077952576 1 0 0 0 5800 600 0 0 10 -10 60 0 1 1 1
21950 (.NET (TP) W)rk) S 900 900 0 0 -1 1077952576 1 0 0 0 300 20 0 0 10 -10 60 0 1 1 1
21999 (new one) S 900 900 0 0 -1 1077952576 1 0 0 0 40 10 0 0 10 -10 60 0 1 1 1
"""

AM_START = f"""\
Starting: Intent {{ cmp={PKG}/com.godot.game.GodotAppLauncher }}
Status: ok
LaunchState: COLD
Activity: {PKG}/com.godot.game.GodotApp
TotalTime: 1384
WaitTime: 1391
Complete
"""

FRAME_WINDOW_LINE = (
    "2026-11-28T10:00:05.1234567Z seq=41 day=12 thread=1 FRAME_WINDOW seconds=5.01 frames=298 fps=59.481 "
    "p95_ms=17.9 max_ms=41.2 speed=3 paused=False network_client=False days_per_second=1.597 pending_seconds=0.01 "
    "managed_heap_bytes=312000000 engine_bytes=220000000 video_bytes=268435456 texture_bytes=200000000 "
    "buffer_bytes=60000000 objects=8000 resources=900 nodes=2100 orphans=0 process_bytes=1500000000 "
    "gc_counts=12/3/1 borders_rebuilt=0 map_revisions=0")

PERFORMANCE_LOG = f"""\
2026-11-28T10:00:00.0000000Z seq=40 day=4 thread=1 QUALITY tier=balanced auto=True mobile=True render_scale=1 adapter="Mali" method=gl_compatibility
{FRAME_WINDOW_LINE}
2026-11-28T10:00:07.5000000Z seq=42 day=13 thread=1 FRAME_STALL frame_ms=184.2 speed=3 paused=False pending_seconds=0.2 phases=gap=2.1/proc=180/drain=0/lf=0/fw=0/fr=0/hud=0/shell=0/globe=0/mod=0/save=0/clk=0 after=none 900ms_ago
2026-11-28T10:00:10.2000000Z seq=43 day=20 thread=1 FRAME_WINDOW seconds=5.07 frames=broken
"""

SYSTEM_SAVES = """\
2026-11-28T10:00:20.0000000Z seq=70 day=30 thread=9 SAVE_BEGIN slot=autosave autosave=True day=30
2026-11-28T10:03:20.0000000Z seq=99 day=60 thread=9 SAVE_BEGIN slot=autosave autosave=True day=60
"""
ERRORS_SAVES = "2026-11-28T10:00:20.1000000Z seq=71 day=30 thread=9 SAVE_EXCEPTION System.InvalidOperationException: No active campaign to save.\n"

BOOT_TRACE = """\
============================================================
Deal or Force Boot Trace | Entry=AndroidOverlay | Detail=os=Android
============================================================
[2026-11-28 10:00:00.100Z +12ms t=1 gc=4.1MB nat=52.0MB] overlay_enter_tree: os=Android user_root=/data/user/0/x/files
[2026-11-28 10:00:04.400Z +4312ms t=1 gc=40.1MB nat=90.0MB] main_menu_ready_done
[2026-11-28 10:00:31.000Z +30912ms t=1 gc=41.0MB nat=91.0MB] menu_enter_campaign: NewCampaign
"""

LOGCAT = """\
--------- beginning of main
1795860000.250 21844 21870 I godot   : [android-boot] stage=overlay_ready renderer=gl_compatibility adapter=Mali-G68
1795860044.901 21844 21901 I godot   : [dof-boot] total_ms=13120 catalogs_ms=800 ui_ms=2100 campaign_ms=6900 map_wait_ms=1500
1795860050.000 21844 21901 E godot   : ERROR: Save failed: No active campaign to save.
"""
