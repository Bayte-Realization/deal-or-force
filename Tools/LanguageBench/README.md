# LanguageBench

One graph kernel (`LongRangeMovement.DistanceField`) and one array pass, written step for step the same in C, Rust, Nim,
Zig, Odin and C#, and timed on the PC and on an Android phone. The numbers and what they mean are in
`docs/LANGUAGE_AND_RUNTIME_BENCH_2026_11_29_RU.md`.

- `kernel.*` - the kernels. Keep every one identical in steps, and build C and Nim with `-ffp-contract=off`.
- `driver.c` - one stopwatch for all native libraries: `driver <library> <graph.bin> [core]`.
- `cs/` - the C# variants, and `run <program.dll> <log> [arguments]` for any console program on Android.
- `host.c` - starts a managed program on Android under Mono or CoreCLR from the runtime packs in the NuGet cache.
- `run.py` - interleaved rounds and medians for a PC folder or a phone's `/data/local/tmp/dofbench`.

`graph.bin` is a dump of the real province graph: a magic number, node count, edge count, offsets, edges,
kilometres, then the source sets. It is not kept in Git. Clean the phone's folder after a run.
