// Command recut derives an independent map pack from the authored world_standard raster.
// Input layers are read-only. Both output directories must be new.
package main

import (
	"fmt"
	"os"
	"runtime"
	"time"
)

func main() {
	runtime.GOMAXPROCS(1)
	valid := len(os.Args) == 3 || len(os.Args) == 5 || len(os.Args) == 6 && os.Args[5] == "--verify-only"
	demand(valid, "recut GAME PROFILE [OUTPUT REPORT [--verify-only]]")
	start := time.Now()
	cfg := profile(os.Args[2])
	g := &World{Source: load(os.Args[1], cfg), P: cfg}
	runtime.GC()
	g.metric()
	if len(os.Args) == 6 {
		g.verify(os.Args[1], os.Args[3], os.Args[4])
		return
	}
	g.partition()
	if cfg.JoinReefs {
		g.groupReefs(os.Args[1])
	}
	g.apportion()
	fmt.Println("masks complete", time.Since(start))
	if len(os.Args) == 5 {
		g.export(os.Args[3])
		g.verify(os.Args[1], os.Args[3], os.Args[4])
	}
	fmt.Println("done", time.Since(start))
}
