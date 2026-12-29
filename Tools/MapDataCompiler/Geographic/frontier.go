package main

import "math"

type step struct {
	Cost  float32
	Cell  int32
	Owner uint16
}
type queue []step

func (h *queue) push(a step) {
	i := len(*h)
	*h = append(*h, a)
	for i > 0 {
		parent := (i - 1) / 2
		if (*h)[parent].Cost <= a.Cost {
			break
		}
		(*h)[i] = (*h)[parent]
		i = parent
	}
	(*h)[i] = a
}
func (h *queue) pop() step {
	a := *h
	top := a[0]
	n := len(a) - 1
	last := a[n]
	i := 0
	for i*2+1 < n {
		j := i*2 + 1
		if j+1 < n && a[j+1].Cost < a[j].Cost {
			j++
		}
		if a[j].Cost >= last.Cost {
			break
		}
		a[i] = a[j]
		i = j
	}
	a[i] = last
	*h = a[:n]
	return top
}

type seed struct {
	Cell, X, Y   int
	Weight, Bias float64
}

func (g *World) mark(p int, bias float64) seed {
	y := p / g.W
	r := float64(g.H) / math.Pi
	return seed{Cell: p, X: p % g.W, Y: y, Weight: 4 * r * r * g.Density[y], Bias: bias}
}
func abs(n int) int {
	if n < 0 {
		return -n
	}
	return n
}

// Squared chord distance on a unit sphere divided by four. Length order matches great-circle distance.
func (g *World) distance(a seed, x, y int) float64 {
	return g.DY[abs(y-a.Y)] + g.Cos[a.Y]*g.Cos[y]*g.DX[abs(x-a.X)]
}

// Farthest-first insertion spreads sites over the whole connected region including narrow peninsulas.
func (g *World) scatter(part Piece) []seed {
	n := len(part.Pixels)
	sites := make([]seed, part.Count)
	start := (uint64(part.Pixels[0]) + uint64(g.P.Salt)) * 0x9e3779b97f4a7c15
	sites[0] = g.mark(int(part.Pixels[start%uint64(n)]), 0)
	best := make([]float64, n)
	for k := 1; k < len(sites); k++ {
		prev := sites[k-1]
		p, farthest := 0, -1.
		for i, q := range part.Pixels {
			cell := int(q)
			y := cell / g.W
			d := g.distance(prev, cell%g.W, y) * g.Density[y]
			if k == 1 || d < best[i] {
				best[i] = d
			}
			if best[i] > farthest {
				p = cell
				farthest = best[i]
			}
		}
		sites[k] = g.mark(p, 0)
	}
	return sites
}

type growth struct {
	*World
	Sites       []seed
	Heap        queue
	Best        []float32
	Label, Base uint16
}

func (a *growth) frontier(p int, owner uint16) {
	site := a.Sites[owner-a.Base]
	for _, q := range neighbours(p, a.W, len(a.Old)) {
		if a.Output[q] != 0 || a.Labels[q] != a.Label {
			continue
		}
		d := float32(a.distance(site, q%a.W, q/a.W)*site.Weight + site.Bias)
		if d < a.Best[q] {
			a.Best[q] = d
			a.Heap.push(step{d, int32(q), owner})
		}
	}
}

// A cell joins only through an already owned edge. No diagonal jumps, crossing water or swapping enclaves.
func (a *growth) flood(part Piece) {
	for _, cell := range part.Pixels {
		a.Output[cell] = 0
		a.Best[cell] = math.MaxFloat32
	}
	for i, s := range a.Sites {
		a.Output[s.Cell] = a.Base + uint16(i)
	}
	for i, s := range a.Sites {
		a.frontier(s.Cell, a.Base+uint16(i))
	}
	left := len(part.Pixels) - len(a.Sites)
	for len(a.Heap) > 0 {
		next := a.Heap.pop()
		p := int(next.Cell)
		if a.Output[p] != 0 {
			continue
		}
		a.Output[p] = next.Owner
		left--
		a.frontier(p, next.Owner)
	}
	demand(left == 0, "%d cells not claimed in part %d", left, a.Label)
}
