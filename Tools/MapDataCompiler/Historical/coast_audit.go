// SPDX-License-Identifier: GPL-3.0-only
package main

import (
	"fmt"
	"strconv"
	"strings"
)

type jurisdiction struct{ state, nation uint16 }

func jurisdictions(table []byte) []jurisdiction {
	rows := indexed(table)
	areas := make([]jurisdiction, len(rows)+1)
	for id := 1; id < len(areas); id++ {
		fields := strings.Split(rows[id], ";")
		require(len(fields) == 5, "incomplete definition table")
		s, err := strconv.ParseUint(fields[3], 10, 16)
		must(err)
		n, err := strconv.ParseUint(fields[4], 10, 16)
		must(err)
		areas[id] = jurisdiction{uint16(s), uint16(n)}
	}
	return areas
}

func (p coastPlan) renamed(id int) int {
	switch id {
	case p.west, p.east:
		return p.main
	case p.count - 1:
		return p.west
	case p.count:
		return p.east
	default:
		return id
	}
}

// Match MapRasterCatalog.RegionFingerprint: row-major, little-endian uint16.
func regionHash(cells []uint16, rows []jurisdiction) uint64 {
	const prime = 1099511628211
	var hash uint64 = 14695981039346656037
	for _, id := range cells {
		state := rows[id].state
		hash = (hash ^ uint64(byte(state))) * prime
		hash = (hash ^ uint64(state>>8)) * prime
	}
	return hash
}

func (p coastPlan) audit(old, next []uint16, before, after []jurisdiction) {
	require(len(old) == width*height && len(next) == len(old), "incorrect raster size")
	require(before[p.west] == (jurisdiction{125, 61}) && before[p.east] == before[p.west], "unexpected coast")
	require(after[p.main] == (jurisdiction{1711, 259}), "unexpected destination")
	seen := make([]int, len(before))
	for cell, id := range old {
		seen[id]++
		require(p.renamed(int(id)) == int(next[cell]), "unexpected change in province grid")
	}
	require(seen[p.west] == 2 && seen[p.east] == 1, "unexpected size of the two coastal pockets")
	for id := 1; id <= p.count; id++ {
		require(seen[id] > 0, "missing source province")
		if id != p.west && id != p.east {
			require(before[id] == after[p.renamed(id)], "unrelated region or control changed")
		}
	}
	fmt.Printf("%s before=%d after=%d coast=%d+3 tail=%d,%d\n", p.pack(), p.count, p.count-2,
		seen[p.main], seen[p.count-1], seen[p.count])
}

func (p coastPlan) stamp(files, originals Files, old, next []uint16) {
	before := jurisdictions(originals["definition.csv"])
	after := jurisdictions(files["definition.csv"])
	p.audit(old, next, before, after)
	expected := strings.TrimSpace(string(originals["region_fingerprint.txt"]))
	prior := strconv.FormatUint(regionHash(old, before), 10)
	current := strconv.FormatUint(regionHash(next, after), 10)
	fmt.Printf("%s regions=%s->%s expected=%s\n", p.pack(), prior, current, expected)
	require(prior == expected, "source region fingerprint mismatch")
	meta := substitute(originals["compiled.json"], prior, current)
	field := func(n int) string { return fmt.Sprintf(`"provinces": %d`, n) }
	files["compiled.json"] = substitute(meta, field(p.count), field(p.count-2))
	files["region_fingerprint.txt"] = []byte(current)
}
