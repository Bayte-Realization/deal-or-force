package main

import (
	"encoding/json"
	"fmt"
	"image"
	"image/png"
	"os"
	"path/filepath"
	"strconv"
	"strings"
)

type Province struct {
	State, Nation int
	Owners        []string
	Lock          bool
}
type Source struct {
	W, H    int
	Old     []uint16
	Def     []Province
	Layers  []string
	Points  [][]string
	Keys    []uint16
	Regions int64
}

// A province ID has meaning only within its own definition table and raster.
// The generator and the output audit must decode the two files as a pair.
type mapDirectory struct{ dir string }

func (m mapDirectory) readGrid(expected, layers int) *Source {
	defs, palette := m.readPalette(layers)
	demand(len(defs) == expected+1, "unexpected province count in %s", m.dir)
	w, h, cells := m.loadRaster(palette)
	return &Source{W: w, H: h, Def: defs, Old: cells, Points: make([][]string, layers)}
}

func (m mapDirectory) readPalette(count int) ([]Province, map[uint32]uint16) {
	file := path(m.dir, "definition.csv")
	defs := []Province{{}}
	palette := map[uint32]uint16{}
	rows(file, func(r []string) {
		demand(len(r) == 6, "expected six definition columns in %s", file)
		id := integer(r[0])
		demand(id == len(defs) && id < 65536, "province numbering discontinuity at %d", id)
		rgb := uint32(0)
		for _, c := range r[1:4] {
			b := integer(c)
			demand(b >= 0 && b <= 255, "invalid colour")
			rgb = rgb<<8 | uint32(b)
		}
		demand(rgb > 0 && palette[rgb] == 0, "duplicate or black province colour at %d", id)
		defs = append(defs, Province{State: integer(r[4]), Nation: integer(r[5]), Owners: make([]string, count)})
		palette[rgb] = uint16(id)
	})
	return defs, palette
}

func (m mapDirectory) loadRaster(palette map[uint32]uint16) (int, int, []uint16) {
	file := path(m.dir, "provinces.png")
	f, e := os.Open(file)
	must(e)
	defer f.Close()
	img, e := png.Decode(f)
	must(e)
	rgb, ok := img.(*image.RGBA)
	demand(ok, "expected opaque 8-bit RGB PNG in %s", file)
	w, h := img.Bounds().Dx(), img.Bounds().Dy()
	demand(w == 5760 && h == 2880, "standard raster expected, got %d × %d", w, h)
	cells := make([]uint16, w*h)
	seen := make([]bool, len(palette)+1)
	for i := range cells {
		pos := i * 4
		col := uint32(rgb.Pix[pos])<<16 | uint32(rgb.Pix[pos+1])<<8 | uint32(rgb.Pix[pos+2])
		if col == 0 {
			continue
		}
		id := palette[col]
		if id == 0 {
			panic(fmt.Sprintf("undefined colour %06x", col))
		}
		cells[i] = id
		seen[id] = true
	}
	for id := 1; id < len(seen); id++ {
		demand(seen[id], "empty input province %d", id)
	}
	return w, h, cells
}

func (s *Source) protect(id int) {
	demand(id > 0 && id < len(s.Def), "invalid protected province %d", id)
	s.Def[id].Lock = true
}

func coordinate(f string, low, high float32) float32 {
	n, e := strconv.ParseFloat(strings.TrimSpace(f), 32)
	must(e)
	value := float32(n)
	demand(value >= low && value <= high, "coordinate %q outside [%g, %g]", f, low, high)
	return value
}

func (s *Source) pointId(key string) uint16 {
	ll := strings.Split(key[1:], ",")
	demand(len(ll) == 2, "invalid coordinate %q", key)
	x := int((coordinate(ll[0], -180, 180) + 180) / 360 * float32(s.W))
	y := int((90 - coordinate(ll[1], -90, 90)) / 180 * float32(s.H))
	return s.Old[min(max(y, 0), s.H-1)*s.W+(x%s.W+s.W)%s.W]
}

func (s *Source) readOwnerRows(file string, layer int) {
	rows(file, func(r []string) {
		demand(len(r) > 1 && r[1] != "", "invalid owner row in %s", file)
		owner := occupation(r)
		if strings.HasPrefix(r[0], "@") {
			id := s.pointId(r[0])
			if id != 0 {
				s.protect(int(id))
			}
			s.Points[layer] = append(s.Points[layer], r[0]+";"+owner)
			return
		}
		id := integer(r[0])
		demand(id > 0 && id < len(s.Def), "out of range %d in %s", id, file)
		s.Def[id].Owners[layer] = owner
	})
}

// A missing controller means the owner holds the ground.
func occupation(fields []string) string {
	if len(fields) < 3 {
		return fields[1]
	}
	if fields[2] == "" || fields[2] == fields[1] {
		return fields[1]
	}
	return fields[1] + ";" + fields[2]
}

func (s *Source) readEpoch(folder string, i int) {
	files, e := filepath.Glob(path(folder, "*.csv"))
	must(e)
	demand(len(files) > 0, "no epoch rows in %s", folder)
	for _, file := range files {
		s.readOwnerRows(file, i)
	}
	regionFile := path(folder, "10_regions.json")
	if _, e := os.Stat(regionFile); os.IsNotExist(e) {
		return
	}
	var b struct{ Regions []struct{ Province int } }
	plainJSON(regionFile, &b)
	for _, r := range b.Regions {
		s.protect(r.Province)
	}
}

func (s *Source) bindKeys() {
	keys := map[string]uint16{}
	s.Keys = make([]uint16, len(s.Def))
	lockCount := 0
	for id, d := range s.Def {
		if id == 0 {
			continue
		}
		key := fmt.Sprintf("%d:%d/%s", d.State, d.Nation, strings.Join(d.Owners, "/"))
		if d.Lock {
			key = fmt.Sprintf("locked:%d", id)
			lockCount++
		}
		if keys[key] == 0 {
			keys[key] = uint16(len(keys) + 1)
		}
		s.Keys[id] = keys[key]
	}
	fmt.Printf("zones=%d locked=%d\n", len(keys), lockCount)
}

func load(game string, c Profile) *Source {
	layers := append([]string{""}, c.Epochs...)
	dir := path(game, "map_data")
	var compiler struct {
		Regions   int64
		Provinces int
	}
	must(json.Unmarshal(bytesOf(path(dir, "compiled.json")), &compiler))
	fp, e := strconv.ParseInt(strings.TrimSpace(string(bytesOf(path(dir, "region_fingerprint.txt")))), 10, 64)
	must(e)
	demand(fp == compiler.Regions, "stale region fingerprint")
	s := mapDirectory{dir}.readGrid(compiler.Provinces, len(layers))
	s.Regions, s.Layers = fp, layers
	for i, name := range s.Layers {
		s.readEpoch(path(game, "history", "provinces", name), i)
		fmt.Printf("layer=%q point rows=%d\n", name, len(s.Points[i]))
	}
	for _, p := range c.Protect {
		s.protect(p)
	}
	if c.LockWater {
		for id, d := range s.Def {
			if id > 0 && d.Nation == 0 {
				s.protect(id)
			}
		}
	}
	s.bindKeys()
	return s
}
