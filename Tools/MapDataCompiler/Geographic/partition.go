package main

import (
	"fmt"
	"math"
	"sort"
)

type Piece struct {
	Pixels []int32
	Lock   bool
	Mass   float64
	Count  int
	JoinAt int
}
type World struct {
	*Source
	P          Profile
	Joined     int
	Labels     []uint16
	Output     []uint16
	Parts      []Piece
	Cos, Sin   []float64
	Density    []float64
	SinX, CosX []float64
	DX, DY     []float64
}

func (g *World) metric() {
	h, w := g.H, g.W
	g.Cos = make([]float64, h)
	g.Sin = make([]float64, h)
	g.Density = make([]float64, h)
	g.SinX = make([]float64, w)
	g.CosX = make([]float64, w)
	g.DX = make([]float64, w)
	g.DY = make([]float64, h)
	for y := 0; y < h; y++ {
		rad := (.5 - (float64(y)+.5)/float64(h)) * math.Pi
		g.Sin[y], g.Cos[y] = math.Sincos(rad)
		t := min(1., max(0., (math.Abs(rad*180/math.Pi)-g.P.Start)/(g.P.End-g.P.Start)))
		g.Density[y] = 1 - (1-g.P.Polar)*t*t*(3-2*t)
		d := math.Sin(float64(y) * math.Pi / (2 * float64(h)))
		g.DY[y] = d * d
	}
	for x := 0; x < w; x++ {
		angle := float64(x) * 2 * math.Pi / float64(w)
		g.SinX[x], g.CosX[x] = math.Sincos(angle)
		d := math.Sin(angle * .5)
		g.DX[x] = d * d
	}
}

// Four neighbours, using an ocean sentinel beyond each pole and wrapping longitude.
func neighbours(p, w, n int) [4]int {
	a, b, c, d := p-1, p+1, p-w, p+w
	if p%w == 0 {
		a += w
	}
	if b%w == 0 {
		b -= w
	}
	if c < 0 {
		c = p
	}
	if d >= n {
		d = p
	}
	return [4]int{a, b, c, d}
}
func (g *World) island(start int, part uint16) Piece {
	key := g.Keys[g.Old[start]]
	pixels := []int32{int32(start)}
	g.Labels[start] = part
	mass := 0.
	for j := 0; j < len(pixels); j++ {
		p := int(pixels[j])
		y := p / g.W
		mass += g.Cos[y] * g.Density[y]
		for _, q := range neighbours(p, g.W, len(g.Old)) {
			if g.Labels[q] == 0 && g.Keys[g.Old[q]] == key {
				g.Labels[q] = part
				pixels = append(pixels, int32(q))
			}
		}
	}
	return Piece{Pixels: pixels, Mass: mass, Count: 1}
}
func (g *World) partition() {
	g.Labels = make([]uint16, len(g.Old))
	g.Parts = []Piece{{}}
	locked := map[uint16]uint16{}
	for p, id := range g.Old {
		if id == 0 || g.Labels[p] != 0 {
			continue
		}
		demand(len(g.Parts) < 65536, "too many components")
		ix := uint16(len(g.Parts))
		if !g.Def[id].Lock {
			g.Parts = append(g.Parts, g.island(p, ix))
			continue
		}
		if locked[id] == 0 {
			locked[id] = ix
			g.Parts = append(g.Parts, Piece{Lock: true, Count: 1})
		}
		n := locked[id]
		g.Labels[p] = n
		g.Parts[n].Pixels = append(g.Parts[n].Pixels, int32(p))
	}
}
func (g *World) seats(i int, divisor float64) int {
	p := &g.Parts[i]
	if p.JoinAt > 0 {
		return 0
	}
	if p.Lock {
		return 1
	}
	return max(1, min(len(p.Pixels)/g.P.MinCells, int(.5+p.Mass/divisor)))
}

// Nearest-integer apportionment with one common divisor for the whole map.
func (g *World) divisor() float64 {
	low, high := .0001, float64(len(g.Old))*2
	for step := 0; step < 55; step++ {
		m := (low + high) * .5
		n := 0
		for i := 1; i < len(g.Parts); i++ {
			n += g.seats(i, m)
		}
		if n > g.P.Target {
			low = m
		} else {
			high = m
		}
	}
	return high
}

// Keep at least one province per island, border enclave and historical pocket.
func (g *World) apportion() {
	demand(len(g.Parts)-1-g.Joined <= g.P.Target, "target lower than protected components")
	high := g.divisor()
	sum, maxArea, maxSeats := 0, 0, 0
	var choices []int
	for i := 1; i < len(g.Parts); i++ {
		p := &g.Parts[i]
		p.Count = g.seats(i, high)
		sum += p.Count
		maxArea = max(maxArea, len(p.Pixels))
		maxSeats = max(maxSeats, p.Count)
		if !p.Lock && p.Count < len(p.Pixels)/g.P.MinCells {
			choices = append(choices, i)
		}
	}
	sort.SliceStable(choices, func(i, j int) bool {
		a, b := g.Parts[choices[i]], g.Parts[choices[j]]
		return a.Mass/(float64(a.Count)+.5) > b.Mass/(float64(b.Count)+.5)
	})
	demand(sum <= g.P.Target && sum+len(choices) >= g.P.Target, "target exceeds capacity")
	for _, i := range choices[:g.P.Target-sum] {
		g.Parts[i].Count++
	}
	fmt.Printf("components=%d max pixels=%d max quota=%d divisor=%.6f target=%d\n", len(g.Parts)-1, maxArea, maxSeats, high, g.P.Target)
}
