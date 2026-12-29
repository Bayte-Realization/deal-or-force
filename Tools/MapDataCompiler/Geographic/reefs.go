package main

import "fmt"

// Detached pixels that already touched a legacy province at a corner can retain that tie.
// A piece with any external land edge may never become a satellite: that would add a route.
func (g *World) shoreIDs(game string) map[uint16]bool {
	list, limits := readCrossings(game)
	reserved := map[uint16]bool{}
	for _, c := range list {
		for _, at := range []point{c.From, c.To} {
			reserved[g.shore(at, limits.CrossingResolveToleranceKm, g.Old)] = true
		}
	}
	return reserved
}
func (g *World) hasExternalEdge(i, cell int) bool {
	for _, q := range neighbours(cell, g.W, len(g.Old)) {
		if g.Old[q] != 0 && int(g.Labels[q]) != i {
			return true
		}
	}
	return false
}

func (g *World) isolated(i int, reserved map[uint16]bool) bool {
	a := g.Parts[i]
	if a.Lock || len(a.Pixels) >= g.P.MinCells {
		return false
	}
	for _, cell := range a.Pixels {
		if reserved[g.Old[cell]] || g.hasExternalEdge(i, int(cell)) {
			return false
		}
	}
	return true
}
func (g *World) corners(cell int) [4]int {
	sides := neighbours(cell, g.W, len(g.Old))
	left := neighbours(sides[0], g.W, len(g.Old))
	right := neighbours(sides[1], g.W, len(g.Old))
	return [4]int{left[2], left[3], right[2], right[3]}
}

// Equal-size ties point to lower labels so even groups of one-pixel islets are acyclic.
func (g *World) eligibleParent(i, label, minimum int) bool {
	p := g.Parts[label]
	if label == i || p.Lock {
		return false
	}
	if len(p.Pixels) < minimum {
		return false
	}
	return len(p.Pixels) > len(g.Parts[i].Pixels) || label < i
}

func (g *World) parentCorner(i int) int {
	pixels := g.Parts[i].Pixels
	bestSize, bestCell := len(pixels), -1
	for _, cell := range pixels {
		for _, q := range g.corners(int(cell)) {
			label := int(g.Labels[q])
			if g.Old[q] == g.Old[cell] && g.eligibleParent(i, label, bestSize) {
				bestSize, bestCell = len(g.Parts[label].Pixels), q
			}
		}
	}
	return bestCell
}
func (g *World) groupReefs(game string) {
	reserved := g.shoreIDs(game)
	for i := 1; i < len(g.Parts); i++ {
		if !g.isolated(i, reserved) {
			continue
		}
		if corner := g.parentCorner(i); corner >= 0 {
			g.Parts[i].JoinAt = corner + 1
			g.Joined++
		}
	}
	fmt.Printf("existing corner ties preserved=%d\n", g.Joined)
}
func (g *World) attachReefs() {
	remaining := g.Joined
	for remaining > 0 {
		last := remaining
		for i := 1; i < len(g.Parts); i++ {
			p := &g.Parts[i]
			if p.JoinAt == 0 {
				continue
			}
			id := g.Output[p.JoinAt-1]
			if id == 0 {
				continue
			}
			g.fill(p.Pixels, id)
			p.JoinAt = 0
			remaining--
		}
		demand(remaining < last, "cyclic reef grouping")
	}
}
