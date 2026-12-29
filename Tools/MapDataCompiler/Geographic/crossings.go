package main

import (
	"fmt"
	"math"
	"sort"
	"strings"
)

type point [2]float64
type crossing struct {
	From, To   point
	IfSeparate bool `json:"if_separate"`
	Open       *bool
}
type distances struct{ CrossingResolveToleranceKm, CrossingMaxSpanKm float64 }

func km(a, b point) float64 {
	const rad = math.Pi / 180
	dlat := math.Sin(.5 * (a[0] - b[0]) * rad)
	dlon := math.Sin(.5 * (a[1] - b[1]) * rad)
	h := dlat*dlat + math.Cos(a[0]*rad)*math.Cos(b[0]*rad)*dlon*dlon
	return 12742 * math.Asin(math.Sqrt(min(1., h)))
}

// Reproduce the shore search used by LandCrossings. Coordinates name shore cells, never province centres.
func (g *World) shore(at point, reach float64, cells []uint16) uint16 {
	step := 180 / float64(g.H)
	row := int((90 - at[0]) / step)
	col := int(math.Floor((180 + at[1]) / step))
	radius := 6371 * math.Pi / float64(g.H)
	dy := int(math.Ceil(reach/radius)) + 1
	dx := int(math.Ceil(reach/(radius*max(.05, math.Cos(at[0]*math.Pi/180))))) + 1
	best := uint16(0)
	for y := max(row-dy, 0); y <= min(g.H-1, row+dy); y++ {
		for i := -dx; i <= dx; i++ {
			x := (col + i + g.W) % g.W
			p := y*g.W + x
			id := cells[p]
			if id == 0 || g.Def[g.Old[p]].Nation == 0 {
				continue
			}
			d := km(at, point{90 - (float64(y)+.5)*step, -180 + (float64(x)+.5)*step})
			winsTie := d == reach && id < best
			if d < reach || winsTie {
				best = id
				reach = d
			}
		}
	}
	return best
}
func pair(a, b uint16) uint32 { return uint32(min(a, b))<<16 | uint32(max(a, b)) }
func (g *World) boundaries(cells []uint16) map[uint32]bool {
	edges := map[uint32]bool{}
	join := func(a, b uint16) {
		if b != 0 && a != b {
			edges[pair(a, b)] = true
		}
	}
	for p, a := range cells {
		if a == 0 {
			continue
		}
		right := p + 1
		if right%g.W == 0 {
			right -= g.W
		}
		join(a, cells[right])
		if below := p + g.W; below < len(cells) {
			join(a, cells[below])
		}
	}
	return edges
}

type routes struct{ edges, used map[uint32]bool }

func (r routes) crossingStatus(a, b uint16, c crossing) string {
	k := pair(a, b)
	switch {
	case a == 0 || b == 0:
		return "shore_not_found"
	case a == b && c.IfSeparate:
		return "same_if_separate"
	case a == b:
		return "same"
	case r.edges[k]:
		return "shared_border"
	case r.used[k]:
		return "duplicate"
	default:
		r.used[k] = true
		return "ok"
	}
}
func readCrossings(game string) (map[string]crossing, distances) {
	var list map[string]crossing
	var limits distances
	plainJSON(path(game, "map_data", "crossings", "00_crossings.json"), &list)
	plainJSON(path(game, "common", "defines", "105_strait_crossings.json"), &limits)
	demand(limits.CrossingResolveToleranceKm > 0 && limits.CrossingMaxSpanKm > 0, "invalid shore tolerances")
	return list, limits
}

func orderedIDs(list map[string]crossing) []string {
	var ids []string
	for key, c := range list {
		if c.Open == nil || *c.Open {
			ids = append(ids, key)
		}
	}
	sort.Strings(ids)
	return ids
}

func (g *World) checkCrossings(game, report string) int {
	list, limits := readCrossings(game)
	ids := orderedIDs(list)
	graph := routes{edges: g.boundaries(g.Output), used: map[uint32]bool{}}
	var rows strings.Builder
	rows.WriteString("crossing;old_from;old_to;new_from;new_to;status\n")
	failed, placed := 0, 0
	for _, key := range ids {
		c := list[key]
		reach := limits.CrossingResolveToleranceKm
		oldA, oldB := g.shore(c.From, reach, g.Old), g.shore(c.To, reach, g.Old)
		a, b := g.shore(c.From, reach, g.Output), g.shore(c.To, reach, g.Output)
		status := graph.crossingStatus(a, b, c)
		if km(c.From, c.To) > limits.CrossingMaxSpanKm {
			status = "too_long"
		}
		if status == "ok" {
			placed++
		} else if status != "same_if_separate" {
			failed++
			fmt.Printf("invalid crossing %s %d → %d (%s)\n", key, a, b, status)
		}
		fmt.Fprintf(&rows, "%s;%d;%d;%d;%d;%s\n", key, oldA, oldB, a, b, status)
	}
	write(path(report, "crossings.csv"), []byte(rows.String()))
	fmt.Printf("links=%d crossings=%d placed=%d invalid=%d\n", len(graph.edges), len(ids), placed, failed)
	return failed
}
