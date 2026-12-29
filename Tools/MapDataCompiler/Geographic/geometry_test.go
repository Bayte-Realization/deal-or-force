package main

import (
	"math"
	"slices"
	"testing"
)

func toy(w, h, target int) *World {
	s := &Source{W: w, H: h, Old: make([]uint16, w*h), Def: []Province{{}, {Nation: 1}, {Nation: 2}}, Keys: []uint16{0, 1, 2}}
	g := &World{Source: s, P: Profile{Start: 42, End: 80, Polar: .26, Salt: 496, Relax: 3, Target: target, MinCells: 4}}
	g.metric()
	return g
}
func TestHaversineAndPolarDemand(t *testing.T) {
	g := toy(360, 180, 4)
	equator := g.mark(90*g.W, 0)
	pole := g.mark(2*g.W, 0)
	if g.distance(equator, 1, 90)-g.distance(equator, 359, 90) > 1e-14 {
		t.Fatal("longitude failed to wrap")
	}
	if g.distance(pole, 1, 2) >= g.distance(equator, 1, 90) {
		t.Fatal("ignored physical longitude shrink")
	}
	for y := 0; y < 90; y++ {
		if math.Abs(g.Density[y]-g.Density[179-y]) > 1e-12 || g.Density[y] > g.Density[y+1] {
			t.Fatal("asymmetric polar rule")
		}
	}
}
func TestProtectedPocketAndDateLine(t *testing.T) {
	g := toy(20, 10, 3)
	for _, x := range []int{0, 1, 18, 19} {
		g.Old[80+x] = 1
	}
	g.Old[82] = 2
	g.Old[125] = 1
	g.Def[2].Lock = true
	g.partition()
	if len(g.Parts) != 4 {
		t.Fatal("expected three domains and the ocean")
	}
	if g.Labels[80] != g.Labels[99] || g.Labels[82] == g.Labels[81] {
		t.Fatal("invalid seam or border")
	}
	g.apportion()
	g.recut()
	if g.Output[125] == g.Output[80] {
		t.Fatal("isolated island assigned to mainland")
	}
	if g.Output[82] == g.Output[81] || g.Output[98] != g.Output[80] {
		t.Fatal("invalid partition")
	}
}
func TestReefsRequirePriorTieAndNoLandEdge(t *testing.T) {
	g := toy(20, 10, 3)
	for _, p := range []int{41, 42, 43, 44, 65, 21 + 60} {
		g.Old[p] = 1
	}
	g.partition()
	id := int(g.Labels[65])
	if !g.isolated(id, nil) || g.parentCorner(id) != 44 {
		t.Fatal("missing old corner tie")
	}
	if g.isolated(id, map[uint16]bool{1: true}) {
		t.Fatal("included ferry anchor")
	}
	g.Old[66] = 2
	if g.isolated(id, nil) {
		t.Fatal("new land route")
	}
	g.Old[66] = 0
	g.Old[44] = 2
	if g.parentCorner(id) != -1 {
		t.Fatal("joined across legacy border")
	}
}
func TestIdentityCrosswalkTies(t *testing.T) {
	s := newSelection(3)
	s.consider(1, 9, 20)
	s.consider(1, 2, 20)
	s.consider(1, 1, 19)
	if s.IDs[1] != 2 {
		t.Fatal("the game chooses the smaller ID on equal overlap")
	}
}
func TestDeterministicGrowth(t *testing.T) {
	generate := func() []uint16 {
		g := toy(80, 40, 25)
		for y := 10; y < 30; y++ {
			for x := 0; x < 70; x++ {
				g.Old[y*80+x] = 1
			}
		}
		for y := 10; y < 23; y++ {
			g.Old[y*80+20] = 0
		}
		g.partition()
		g.apportion()
		g.recut()
		if len(g.sources()) != 26 {
			t.Fatal("wrong number of IDs")
		}
		g.Old = g.Output
		g.Keys = make([]uint16, 26)
		g.Def = make([]Province, 26)
		for i := range g.Keys {
			g.Keys[i] = uint16(i)
		}
		g.partition()
		if len(g.Parts) != 26 {
			t.Fatal("unconnected generated polygons")
		}
		return g.Output
	}
	if !slices.Equal(generate(), generate()) {
		t.Fatal("unstable generation")
	}
}
func TestCrossingRules(t *testing.T) {
	roads := map[uint32]bool{pair(5, 6): true}
	used := map[uint32]bool{}
	tests := []struct {
		a, b   uint16
		status string
	}{{0, 1, "shore_not_found"}, {2, 2, "same_if_separate"}, {6, 5, "shared_border"}, {3, 2, "ok"}, {2, 3, "duplicate"}}
	for _, r := range tests {
		if got := (routes{roads, used}).crossingStatus(r.a, r.b, crossing{IfSeparate: true}); got != r.status {
			t.Errorf("%v got %s", r, got)
		}
	}
}

func requireFailure(t *testing.T, run func()) {
	t.Helper()
	defer func() {
		if recover() == nil {
			t.Fatal("validation accepted invalid data")
		}
	}()
	run()
}

func TestGeographicIdentity(t *testing.T) {
	c := profile("geographic.json")
	c.Target++
	requireFailure(t, c.checkIdentity)
	c.MapID = "map_of_my_own"
	c.checkIdentity()
	c.Target--
	requireFailure(t, c.checkIdentity)
}

func TestOverlayCoordinates(t *testing.T) {
	g := toy(8, 4, 2)
	g.Old[0], g.Old[24] = 1, 2
	if g.pointId("@-180,90") != 1 || g.pointId("@180,-90") != 2 {
		t.Fatal("boundary coordinates lost their province")
	}
	for _, key := range []string{"@-181,0", "@181,0", "@0,-91", "@0,91", "@NaN,0", "@1,inf", "@,0", "@2"} {
		requireFailure(t, func() { g.pointId(key) })
	}
}

func TestRejectChangedLayers(t *testing.T) {
	g := toy(20, 10, 1)
	g.Old[0], g.Old[1] = 1, 2
	g.Output = make([]uint16, len(g.Old))
	g.Output[0], g.Output[1] = 1, 1
	requireFailure(t, func() { g.sources() })
	g.Old[1] = 0
	requireFailure(t, func() { g.sources() })
}

func TestRejectSplitAnchor(t *testing.T) {
	g := toy(20, 10, 2)
	g.Old[0], g.Old[1] = 1, 1
	g.Def[1].Lock = true
	g.Output = make([]uint16, len(g.Old))
	g.Output[0], g.Output[1] = 1, 2
	folder := t.TempDir()
	requireFailure(t, func() { g.correspond(folder) })
}

func TestOccupationKeys(t *testing.T) {
	held := occupation([]string{"1", "AAA", "AAA"})
	unopposed := occupation([]string{"2", "AAA"})
	occupied := occupation([]string{"3", "AAA", "BBB"})
	if held != unopposed || held == occupied {
		t.Fatal("occupation must be a protected boundary")
	}
}
