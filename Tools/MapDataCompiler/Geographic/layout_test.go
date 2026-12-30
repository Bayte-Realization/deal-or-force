package main

import "testing"

func TestReleasedTripoints(t *testing.T) {
	const pak, irn = 962*5760 + 3853, 963*5760 + 3854
	const tgo, gha = 1262*5760 + 2878, 1262*5760 + 2879
	ids := make([]uint16, gha+2)
	ids[pak], ids[irn] = 14828, 14430
	ids[tgo], ids[gha] = 21030, 21009
	snapshot := func() [4]uint16 { return [4]uint16{ids[pak], ids[irn], ids[tgo], ids[gha]} }
	original := snapshot()
	expected := [4]uint16{14430, 14828, 21009, 21030}
	swapTripoints(ids)
	if snapshot() != expected {
		t.Fatal("wrong corrected Geographic IDs")
	}
	swapTripoints(ids)
	if snapshot() != original {
		t.Fatal("reversal changed seed order")
	}
}

func TestNumberingDigest(t *testing.T) {
	const digest = "edada1061b454478bd336469812f462d35991d1b90ea07d71716af8ad2dadd4f"
	ids := []uint16{0x1234, 0xffff, 0, 0xcdef}
	requireGrid(ids, digest)
	ids[0], ids[1] = ids[1], ids[0]
	requireFailure(t, func() { requireGrid(ids, digest) })
}

func TestReleasedLayoutScope(t *testing.T) {
	g := &World{Source: &Source{Regions: correctedRegions}, P: Profile{MapID: "author_map"}}
	g.verifyNumbering()
	g.P.MapID = "world_geographic"
	g.Regions = 687815958308776529
	g.verifyNumbering()
	g.Regions = correctedRegions
	requireFailure(t, g.verifyNumbering)
	g.W, g.H = 5760, 2880
	requireFailure(t, g.verifyNumbering)
	requireFailure(t, g.beginCut)
}
