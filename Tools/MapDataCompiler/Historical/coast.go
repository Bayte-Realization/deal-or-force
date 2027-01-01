// SPDX-License-Identifier: GPL-3.0-only
package main

import (
	"fmt"
	"path/filepath"
)

// Keep the four published grids intact. Only a new 2024 world uses these
// editions. The two freed numbers carry the last two districts, in order.
type coastPlan struct {
	family                  string
	count, west, east, main int
	rasterSHA               string
}

const standardFamily = "world_standard"

var coastPlans = []coastPlan{
	{standardFamily, 34140, 18847, 18872, 18735, "f4b359f7b15706f72113aad9a829315aafc4e3051d26a76f18fee6b848ae0bfa"},
	{"world_compact", 10370, 5148, 5159, 5090, "0a24b86a78e7f69305184b00a116d87783464d815e87a7af45d553bd5cde9c3e"},
	{"world_tactical", 18493, 9456, 9484, 9344, "d313e51fcfc574c97f94ac920c92da3058c4967030d8f25788a6176810259945"},
	{"world_geographic", 34000, 9393, 9407, 9270, "606dde710e7bf198199451d6d06bf016565bf0920148180d8ef69ac5c8011059"},
}

func (p coastPlan) pack() string { return p.family + "_2024" }

// This works on the source colour indices. The other RGB values (including
// the two manually assigned Berlin colours) are left exactly where they are.
func (p coastPlan) union(source []byte) []byte {
	mask := Mask{SHA: p.rasterSHA, Cuts: []District{
		{Parent: p.west, ID: p.main, Runs: [][]int{{750*width + 3530, 2}}},
		{Parent: p.east, ID: p.main, Runs: [][]int{{751*width + 3534, 1}}},
	}}
	return mask.raster(source)
}

func (site Site) coastalInputs(p coastPlan) Files {
	folder := filepath.Join(site.source, "maps", p.family)
	owners := folder
	if p.family == standardFamily {
		folder = filepath.Join(site.source, "map_data")
		owners = filepath.Join(site.source, "history", "provinces")
	}
	files := Files{"ownership.csv": read(filepath.Join(owners, "ownership.csv"))}
	for _, name := range []string{"provinces.png", "definition.csv", "compiled.json", "region_fingerprint.txt"} {
		files[name] = read(filepath.Join(folder, name))
	}
	if p.family == standardFamily {
		files["extra"] = read(filepath.Join(owners, "zz_micro_entities.csv"))
	} else {
		files["map.json"] = read(filepath.Join(folder, "map.json"))
	}
	if p.family == "world_compact" {
		raw := read(filepath.Join(folder, "source_states.png"))
		require(digest(raw) == compactRegions, "unexpected Compact source_states.png")
		files["source_states.png"] = raw
	}
	return files
}

func (site Site) coastalMaps() {
	standard := site.coastalInputs(coastPlans[0])
	cells := labels(standard, coastPlans[0].count)
	for _, plan := range coastPlans {
		originals, old := standard, cells
		if plan.family != standardFamily {
			originals = site.coastalInputs(plan)
			old = labels(originals, plan.count)
		}

		files := plan.reindex(originals)
		next := labels(files, plan.count-2)
		plan.stamp(files, originals, old, next)
		tables := walkTables(cells, next, coastPlans[0].count, plan.count-2)
		walk := packedWalk(plan.pack(), standard, files, tables)

		site.deliver(filepath.Join("maps", plan.family, site.year), files)
		key := fmt.Sprintf("%s-%s.json", standardFamily, plan.pack())
		site.deliver(filepath.Join("common", "map_crosswalks"), Files{key: walk})
	}
}
