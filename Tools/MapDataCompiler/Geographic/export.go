package main

import (
	"encoding/json"
	"fmt"
	"image"
	"image/png"
	"os"
	"runtime"
	"strings"
)

func write(file string, data []byte) { must(os.WriteFile(file, data, 0644)) }
func metadata(file string, obj any) {
	data, e := json.MarshalIndent(obj, "", "  ")
	must(e)
	write(file, append(data, '\n'))
}
func create(path string) { must(os.Mkdir(path, 0755)) }
func (g *World) sources() []uint16 {
	g.verifyNumbering()
	first := make([]uint16, g.P.Target+1)
	for p, id := range g.Output {
		old := g.Old[p]
		if (id == 0) != (old == 0) {
			panic(fmt.Sprintf("water mismatch at %d", p))
		}
		if id == 0 {
			continue
		}
		if first[id] == 0 {
			first[id] = old
		}
		if g.Keys[first[id]] != g.Keys[old] {
			panic(fmt.Sprintf("territory history mismatch at %d", p))
		}
	}
	for i, id := range first[1:] {
		demand(id != 0, "missing generated province %d", i+1)
	}
	return first
}
func colour(i uint16) uint32 { return (uint32(i) * 0x9e3779b1) & 0xffffff }
func (g *World) exportRaster(out string) {
	img := image.NewRGBA(image.Rect(0, 0, g.W, g.H))
	for p, id := range g.Output {
		rgb := colour(id)
		px := img.Pix[p*4 : p*4+4]
		px[0], px[1], px[2], px[3] = byte(rgb>>16), byte(rgb>>8), byte(rgb), 255
	}
	f, e := os.Create(path(out, "provinces.png"))
	must(e)
	must(png.Encode(f, img))
	must(f.Close())
}
func (g *World) exportRows(out string, first []uint16) {
	var defs, owners strings.Builder
	defs.WriteString("province_id;r;g;b;state_id;nation_id\n")
	owners.WriteString("province;owner;controller\n")
	for i, id := range first {
		if i == 0 {
			continue
		}
		src := g.Def[id]
		rgb := colour(uint16(i))
		fmt.Fprintf(&defs, "%d;%d;%d;%d;%d;%d\n", i, rgb>>16, (rgb>>8)&255, rgb&255, src.State, src.Nation)
		if src.Owners[0] != "" {
			fmt.Fprintf(&owners, "%d;%s\n", i, src.Owners[0])
		}
	}
	for _, line := range g.Points[0] {
		fmt.Fprintln(&owners, line)
	}
	write(path(out, "definition.csv"), []byte(defs.String()))
	write(path(out, "ownership.csv"), []byte(owners.String()))
	for _, name := range []string{"definition.csv.import", "ownership.csv.import"} {
		write(path(out, name), []byte("[remap]\n\nimporter=\"keep\"\n"))
	}
}
func (g *World) manifest(out string) {
	en, ru := g.P.NameEN, g.P.NameRU
	descEN, descRU := g.P.DescriptionEN, g.P.DescriptionRU
	// Legacy profile fields only describe a fallback. Rebuild this raster from the full JSON profile.
	metadata(path(out, "map.json"), map[string]any{
		"id": g.P.MapID, "name": en, "name_en": en, "name_ru": ru,
		"description": descEN, "description_en": descEN, "description_ru": descRU, "author": "Bayte Realization",
		"cells_per_province": 162, "disputed_cells_per_province": 162, "polar_from_latitude": g.P.Start,
		"prefer_connected_deployment": true, "cover_opening_fronts": true,
		"populated_share": .72, "siberia_multiplier": 1, "polar_multiplier": 1 / g.P.Polar,
		"minimum_province_cells": g.P.MinCells, "inherit_base_hydrology": true,
		"provinces": "provinces.png", "definition": "definition.csv", "ownership": "ownership.csv",
	})
	metadata(path(out, "compiled.json"), map[string]any{"regions": g.Regions, "provinces": g.P.Target})
	write(path(out, "region_fingerprint.txt"), []byte(fmt.Sprint(g.Regions)))
}
func (g *World) export(out string) {
	create(out)
	g.finishCut()
	first := g.sources()
	runtime.GC()
	g.exportRows(out, first)
	g.exportRaster(out)
	g.manifest(out)
}
