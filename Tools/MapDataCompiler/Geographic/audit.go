package main

import (
	"fmt"
	"runtime"
	"slices"
	"strings"
)

func (g *World) inspectManifest(out string) {
	var manifest struct{ ID, Provinces, Definition, Ownership string }
	var stamp struct {
		Provinces int
		Regions   int64
	}
	plainJSON(path(out, "map.json"), &manifest)
	plainJSON(path(out, "compiled.json"), &stamp)
	demand(manifest.ID == g.P.MapID, "wrong map ID")
	demand(manifest.Provinces == "provinces.png" && manifest.Definition == "definition.csv", "unexpected raster paths")
	demand(manifest.Ownership == "ownership.csv", "unexpected ownership path")
	demand(stamp.Provinces == g.P.Target && stamp.Regions == g.Regions, "stale compiled metadata")
	fp := strings.TrimSpace(string(bytesOf(path(out, "region_fingerprint.txt"))))
	demand(fp == fmt.Sprint(g.Regions), "wrong source fingerprint")
}

func (g *World) inspectSource(out string) {
	pack := mapDirectory{out}.readGrid(g.P.Target, 1)
	demand(g.W == pack.W && g.H == pack.H, "raster dimensions differ")
	if g.Output != nil {
		demand(slices.Equal(g.Output, pack.Old), "PNG did not round-trip")
	}
	g.Output = pack.Old
	ids := g.sources()
	pack.readOwnerRows(path(out, "ownership.csv"), 0)
	demand(slices.Equal(pack.Points[0], g.Points[0]), "point overlays changed")
	for i, id := range ids[1:] {
		a, b := g.Def[id], pack.Def[i+1]
		demand(a.State == b.State && a.Nation == b.Nation, "state or nation mismatch at %d", i+1)
		demand(a.Owners[0] == b.Owners[0], "numeric ownership mismatch at %d", i+1)
	}
	fmt.Printf("verified %d cells in %d layers; ownership overlays=%d\n", len(pack.Old), len(g.Layers), len(pack.Points[0]))
}

func (g *World) verify(game, out, report string) {
	create(report)
	runtime.GC()
	g.inspectManifest(out)
	g.inspectSource(out)
	runtime.GC()
	g.walk(game, out, report)
	bad := g.checkCrossings(game, report)
	demand(bad == 0, "%d invalid crossings", bad)
	metadata(path(report, "profile.json"), g.P)
}
