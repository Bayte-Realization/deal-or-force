package main

import (
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"encoding/json"
	"fmt"
	"path/filepath"
	"strconv"
	"strings"
)

// Use the actual palette, including Standard's manually assigned colours.
func labels(files Files, count int) []uint16 {
	rows := indexed(files["definition.csv"])
	require(len(rows) == count, "unexpected definition count")
	ids := map[uint32]uint16{0: 0}
	for id := 1; id <= count; id++ {
		fields := strings.Split(rows[id], ";")
		require(len(fields) == 5, "invalid definition")
		var rgb uint32
		for _, component := range fields[:3] {
			value, err := strconv.ParseUint(component, 10, 8)
			must(err)
			rgb = rgb<<8 | uint32(value)
		}
		_, used := ids[rgb]
		require(!used, "duplicate province colour")
		ids[rgb] = uint16(id)
	}
	grid := original(files["provinces.png"])
	cells := make([]uint16, width*height)
	for i := range cells {
		p := grid.Pix[i*4:]
		id, ok := ids[uint32(p[0])<<16|uint32(p[1])<<8|uint32(p[2])]
		require(ok, "unlisted province colour")
		cells[i] = id
	}
	return cells
}

type partners struct {
	ids   []uint16
	votes []int
}

func (p partners) add(id, other uint16, count int) {
	winsTie := count == p.votes[id] && other < p.ids[id]
	if count > p.votes[id] || winsTie {
		p.ids[id], p.votes[id] = other, count
	}
}

func (p partners) write(buf *bytes.Buffer) {
	for _, id := range p.ids[1:] {
		// Both shipped grids have full coverage. Do not silently guess a region fallback.
		require(id != 0, "missing crosswalk partner")
	}
	must(binary.Write(buf, binary.LittleEndian, int32(len(p.ids))))
	must(binary.Write(buf, binary.LittleEndian, p.ids))
}

// ProvinceCrosswalk.Build selects the largest overlap in cells, with the smaller
// ID winning ties. Its packed tables store sourceOf first, targetOf second.
func walkTables(source, target []uint16, fromCount, toCount int) []byte {
	counts := make(map[[2]uint16]int)
	for i, from := range source {
		if to := target[i]; from != 0 && to != 0 {
			counts[[2]uint16{from, to}]++
		}
	}
	sourceOf := partners{make([]uint16, toCount+1), make([]int, toCount+1)}
	targetOf := partners{make([]uint16, fromCount+1), make([]int, fromCount+1)}
	for pair, n := range counts {
		sourceOf.add(pair[1], pair[0], n)
		targetOf.add(pair[0], pair[1], n)
	}
	var buf bytes.Buffer
	sourceOf.write(&buf)
	targetOf.write(&buf)
	return buf.Bytes()
}

func inputSHA(source, target Files) string {
	h := sha256.New()
	for _, files := range []Files{source, target} {
		raster := sha256.Sum256(files["provinces.png"])
		table := sha256.Sum256(bytes.ReplaceAll(files["definition.csv"], []byte("\r\n"), []byte("\n")))
		h.Write(raster[:])
		h.Write(table[:])
	}
	return fmt.Sprintf("%X", h.Sum(nil))
}

type crosswalk struct {
	Format    string `json:"format"`
	From      string `json:"from"`
	To        string `json:"to"`
	Inputs    string `json:"inputs_sha256"`
	TablesSHA string `json:"tables_sha256"`
	Tables    []byte `json:"tables"`
}

func matchesSalvador(source, target []uint16) bool {
	cells := 0
	for i, from := range source {
		chosen := from == 29478 || from == 29525
		if chosen != (target[i] == 10371) {
			return false
		}
		if chosen {
			cells++
		}
	}
	return cells == 174
}

func (site Site) salvadorWalk(pack string, target Files) []byte {
	load := func(name string) []byte { return read(filepath.Join(site.source, "map_data", name)) }
	source := Files{"definition.csv": load("definition.csv"), "provinces.png": load("provinces.png")}
	from, to := labels(source, 34140), labels(target, 10371)
	require(matchesSalvador(from, to), "Compact 1986 must follow Standard 29478 and 29525 exactly")
	tables := walkTables(from, to, 34140, 10371)
	return packedWalk(pack, source, target, tables)
}

func packedWalk(pack string, source, target Files, tables []byte) []byte {
	doc := crosswalk{
		Format: "DOFXWALK1", From: "world_standard", To: pack,
		Inputs: inputSHA(source, target), TablesSHA: strings.ToUpper(digest(tables)), Tables: tables,
	}
	raw, err := json.MarshalIndent(doc, "", "  ")
	must(err)
	return append(raw, '\n')
}
