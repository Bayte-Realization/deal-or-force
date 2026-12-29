package main

import (
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"fmt"
	"math"
	"sort"
	"strings"
)

type overlap struct {
	Cells int
	Area  float64
}
type selection struct {
	IDs    []uint16
	Scores []int
}

func newSelection(n int) selection { return selection{make([]uint16, n), make([]int, n)} }
func (s selection) consider(id, partner uint16, count int) {
	winsTie := count == s.Scores[id] && partner < s.IDs[id]
	if count > s.Scores[id] || winsTie {
		s.Scores[id] = count
		s.IDs[id] = partner
	}
}
func (g *World) overlaps() map[uint32]*overlap {
	table := make(map[uint32]*overlap, 100000)
	// Integral of cos(latitude) over a pixel, on the same 6371-km sphere as the campaign.
	step := math.Pi / float64(g.H)
	scale := 6371 * 6371 * step * 2 * math.Sin(step*.5)
	for p, old := range g.Old {
		if old == 0 {
			continue
		}
		key := uint32(old)<<16 | uint32(g.Output[p])
		row := table[key]
		if row == nil {
			row = &overlap{}
			table[key] = row
		}
		row.Cells++
		row.Area += scale * g.Cos[p/g.W]
	}
	return table
}
func (g *World) correspond(report string) (selection, selection) {
	oldOf := newSelection(g.P.Target + 1)
	newOf := newSelection(len(g.Def))
	table := g.overlaps()
	keys := make([]uint32, 0, len(table))
	for key := range table {
		keys = append(keys, key)
	}
	sort.Slice(keys, func(i, j int) bool { return keys[i] < keys[j] })
	var rows strings.Builder
	rows.WriteString("standard_id;new_id;pixels;km2\n")
	for _, key := range keys {
		old, id := uint16(key>>16), uint16(key)
		row := table[key]
		if g.Def[old].Lock {
			demand(newOf.IDs[old] == 0, "protected province %d was split", old)
		}
		oldOf.consider(id, old, row.Cells)
		newOf.consider(old, id, row.Cells)
		fmt.Fprintf(&rows, "%d;%d;%d;%.6f\n", old, id, row.Cells, row.Area)
	}
	write(path(report, "overlap.csv"), []byte(rows.String()))
	return oldOf, newOf
}
func digest(game, out string) string {
	var parts []byte
	for _, folder := range []string{path(game, "map_data"), out} {
		raw := sha256.Sum256(bytesOf(path(folder, "provinces.png")))
		csv := bytes.ReplaceAll(bytesOf(path(folder, "definition.csv")), []byte("\r\n"), []byte("\n"))
		rows := sha256.Sum256(csv)
		parts = append(parts, raw[:]...)
		parts = append(parts, rows[:]...)
	}
	return fmt.Sprintf("%X", sha256.Sum256(parts))
}
func (g *World) walk(game, out, report string) {
	oldOf, newOf := g.correspond(report)
	var data bytes.Buffer
	for _, s := range []selection{oldOf, newOf} {
		must(binary.Write(&data, binary.LittleEndian, int32(len(s.IDs))))
		must(binary.Write(&data, binary.LittleEndian, s.IDs))
	}
	metadata(path(report, "world_standard-"+g.P.MapID+".json"), map[string]any{
		"format": "DOFXWALK1", "from": "world_standard", "to": g.P.MapID,
		"inputs_sha256": digest(game, out), "tables_sha256": fmt.Sprintf("%X", sha256.Sum256(data.Bytes())), "tables": data.Bytes(),
	})
	reciprocal := 0
	var kept strings.Builder
	kept.WriteString("standard_id;new_id;pixels;state_id;nation_id\n")
	for i, id := range newOf.IDs[1:] {
		old := i + 1
		demand(id > 0, "legacy ID %d lost", old)
		mutual := oldOf.IDs[id] == uint16(old)
		if mutual {
			reciprocal++
		}
		if !g.Def[old].Lock {
			continue
		}
		demand(mutual && newOf.Scores[old] == oldOf.Scores[id], "protected ID %d changed", old)
		fmt.Fprintf(&kept, "%d;%d;%d;%d;%d\n", old, id, oldOf.Scores[id], g.Def[old].State, g.Def[old].Nation)
	}
	write(path(report, "protected.csv"), []byte(kept.String()))
	fmt.Printf("all %d → %d, reciprocal=%d, protected anchors intact\n", len(newOf.IDs)-1, len(oldOf.IDs)-1, reciprocal)
}
