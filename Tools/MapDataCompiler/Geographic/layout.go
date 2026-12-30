package main

import (
	"crypto/sha256"
	"encoding/binary"
	"fmt"
)

// The two boundary corrections change connected components and hence the
// order of every later seed. Rebuild the released layout first, then move
// the four labels together. All changes happen on private decoded arrays.
const (
	correctedRegions    = 242706353798023849
	correctedStandard   = "cdd8e85dbf34db8bfb6b6936a935da166d0daa450ed5d22235dcf2f345b417be"
	correctedGeographic = "7d83a29f3ae9837a665ba414e7eb40cf8c7d43c8c822d2d4032c26c1dc54b286"
)

func (g *World) releasedLayout() bool {
	if g.P.MapID != "world_geographic" || g.Regions != correctedRegions {
		return false
	}
	demand(g.W == 5760 && g.H == 2880, "unexpected size for the released Geographic map")
	return true
}

func swapTripoints(ids []uint16) {
	p, q := 962*5760+3853, 963*5760+3854
	ids[p], ids[q] = ids[q], ids[p]
	p, q = 1262*5760+2878, 1262*5760+2879
	ids[p], ids[q] = ids[q], ids[p]
}

// The digest pins every ID, independent of PNG compression and host byte order.
func requireGrid(ids []uint16, expected string) {
	h := sha256.New()
	var buffer [8192]byte
	for len(ids) != 0 {
		n := min(len(ids), len(buffer)/2)
		for i, id := range ids[:n] {
			binary.LittleEndian.PutUint16(buffer[2*i:], id)
		}
		h.Write(buffer[:2*n])
		ids = ids[n:]
	}
	actual := fmt.Sprintf("%x", h.Sum(nil))
	demand(actual == expected, "released layout changed: got %s, expected %s; use a distinct map ID and province count for a new layout", actual, expected)
}

func (g *World) beginCut() {
	if g.releasedLayout() {
		requireGrid(g.Old, correctedStandard)
		swapTripoints(g.Old)
	}
	g.partition()
}

func (g *World) finishCut() {
	g.recut()
	if g.releasedLayout() {
		swapTripoints(g.Old)
		swapTripoints(g.Output)
	}
}

// Also checked by --verify-only, which never transposes its inputs.
func (g *World) verifyNumbering() {
	if g.releasedLayout() {
		requireGrid(g.Old, correctedStandard)
		requireGrid(g.Output, correctedGeographic)
	}
}
