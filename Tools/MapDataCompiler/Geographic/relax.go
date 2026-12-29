package main

import (
	"fmt"
	"math"
	"time"
)

type center struct {
	X, Y, Z, Mass float64
	Count         int
	Projection    float64
	Chosen        int
}

func (a *growth) centers(part Piece) []center {
	centers := make([]center, len(a.Sites))
	for i := range centers {
		centers[i].Projection = -math.MaxFloat64
	}
	for _, cell := range part.Pixels {
		s := &centers[a.Output[cell]-a.Base]
		x, y := int(cell)%a.W, int(cell)/a.W
		demand := a.Cos[y] * a.Density[y]
		weight := demand * a.Density[y]
		s.X += weight * a.Cos[y] * a.CosX[x]
		s.Y += weight * a.Cos[y] * a.SinX[x]
		s.Z += weight * a.Sin[y]
		s.Mass += demand
		s.Count++
	}
	// Project back to an owned cell, including slivers near islands and the date line.
	for _, cell := range part.Pixels {
		s := &centers[a.Output[cell]-a.Base]
		x, y := int(cell)%a.W, int(cell)/a.W
		v := a.Cos[y]*(s.X*a.CosX[x]+s.Y*a.SinX[x]) + s.Z*a.Sin[y]
		if v > s.Projection {
			s.Chosen = int(cell)
			s.Projection = v
		}
	}
	return centers
}
func (a *growth) advance(centers []center, target float64, repair bool) int {
	tiny := 0
	for i, s := range centers {
		prev := a.Sites[i]
		bias := .70*prev.Bias + .115*(s.Mass-target)
		if repair {
			bias = prev.Bias
		}
		if s.Count < a.P.MinCells {
			tiny++
			bias -= .22 * target
		}
		a.Sites[i] = a.mark(s.Chosen, bias)
	}
	return tiny
}
func (a *growth) grow(part Piece) int {
	if part.Count == 1 {
		a.fill(part.Pixels, a.Base)
		return 0
	}
	a.Sites = a.scatter(part)
	target := part.Mass / float64(part.Count)
	tiny := 0
	for n := 0; n <= a.P.Relax+8; n++ {
		a.flood(part)
		centers := a.centers(part)
		tiny = a.advance(centers, target, n >= a.P.Relax)
		if n >= a.P.Relax && tiny == 0 {
			break
		}
	}
	return tiny
}
func (g *World) fill(pixels []int32, id uint16) {
	for _, cell := range pixels {
		g.Output[cell] = id
	}
}

func (g *World) recut() {
	g.Output = make([]uint16, len(g.Old))
	a := growth{World: g, Best: make([]float32, len(g.Old))}
	start := time.Now()
	base, tiny, threshold := 1, 0, 5000
	for i, part := range g.Parts[1:] {
		if part.JoinAt > 0 {
			continue
		}
		a.Base = uint16(base)
		a.Label = uint16(i + 1)
		tiny += a.grow(part)
		base += part.Count
		if base > threshold {
			fmt.Printf("assigned=%d internal slivers=%d elapsed=%v\n", base-1, tiny, time.Since(start))
			threshold += 5000
		}
	}
	demand(base == g.P.Target+1, "unexpected assigned count")
	g.attachReefs()
	fmt.Printf("all assigned; undersized generated cells=%d\n", tiny)
	demand(tiny == 0, "profile creates %d avoidable slivers; reduce target or minimum cell count", tiny)
	g.Labels = nil
	g.Parts = nil
}
