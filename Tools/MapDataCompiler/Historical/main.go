// Command Historical builds historical district layers from the original maps and cell masks.
package main

import (
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"flag"
	"fmt"
	"log"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
)

const width, height = 5760, 2880
const early = "1619"
const compactRegions = "a946bf4d6ecbd9e8171137eaeb1a45d4c3907082fb1958459725e5c941035e37"

type District struct {
	ID         int     `json:"id"`
	Parent     int     `json:"of"`
	Owner      string  `json:"owner"`
	Controller string  `json:"controller"`
	Runs       [][]int `json:"runs"`
}

// An old province may need a new holder once its provisional seat is replaced.
type Reassignment struct {
	ID    int    `json:"id"`
	Owner string `json:"owner"`
}

type Mask struct {
	Reassign *Reassignment `json:"reassign,omitempty"`
	Version  int           `json:"version"`
	Scenario string        `json:"scenario"`
	Map      string        `json:"map"`
	Width    int           `json:"width"`
	Height   int           `json:"height"`
	Base     int           `json:"base_count"`
	SHA      string        `json:"sha256"`
	Cuts     []District    `json:"cuts"`
}

type Site struct {
	source, masks, output, year string
	verify                      bool
}

type layer struct {
	key             string
	base, additions int
}

type Files map[string][]byte

func main() {
	log.SetFlags(0)
	log.SetPrefix("Historical: ")
	var site Site
	flag.StringVar(&site.source, "game", "", "read-only source game directory")
	flag.StringVar(&site.masks, "masks", ".", "directory containing the masks")
	flag.StringVar(&site.year, "year", early, "scenario to build (1619, 1986 or 2024)")
	flag.StringVar(&site.output, "out", "", "separate output game directory")
	flag.BoolVar(&site.verify, "verify", false, "rebuild in memory and compare every file")
	flag.Parse()
	require(flag.NArg() == 0, "use named flags only")
	if site.source == "" || site.output == "" {
		flag.Usage()
		os.Exit(2)
	}
	site.guard()
	if site.year == "2024" {
		site.coastalMaps()
		return
	}
	if site.year == "1986" {
		site.generate(layer{"world_compact", 10370, 1})
		return
	}
	require(site.year == early, "unsupported scenario")
	site.generate(layer{"world_compact", 10370, 19})
	site.generate(layer{"world_tactical", 18493, 2})
}

func must(err error) {
	if err != nil {
		log.Fatal(err)
	}
}

func require(valid bool, what string) {
	if !valid {
		log.Fatal(what)
	}
}

func read(name string) []byte {
	data, err := os.ReadFile(name)
	must(err)
	return data
}

func digest(data []byte) string {
	value := sha256.Sum256(data)
	return hex.EncodeToString(value[:])
}

func (site Site) guard() {
	src, err := os.Stat(site.source)
	must(err)
	require(src.IsDir(), "missing source game")
	if site.verify {
		return
	}
	base, err := filepath.Abs(site.source)
	must(err)
	out, err := filepath.Abs(site.output)
	must(err)
	rel, err := filepath.Rel(base, out)
	require(err != nil || !filepath.IsLocal(rel), "generate outside the source game directory")
	dest, err := os.Stat(out)
	if os.IsNotExist(err) {
		return
	}
	must(err)
	require(!os.SameFile(src, dest), "output must differ from source")
}

var tagPattern = regexp.MustCompile("^[A-Z]{3,4}$")

func (d District) validate(id, original int) {
	require(d.ID == id && id <= 65535, "nonconsecutive ID")
	require(d.Parent > 0 && d.Parent <= original, "invalid parent province")
	require(d.Owner == d.Controller && tagPattern.MatchString(d.Owner), "unexpected district assignment")
	require(len(d.Runs) > 0, "empty cut")
}

func (m Mask) packID() string { return m.Map + "_" + m.Scenario }

func (site Site) readMask(key string) Mask {
	var m Mask
	name := key
	if site.year != early {
		name += "_" + site.year
	}
	raw := read(filepath.Join(site.masks, name+".json"))
	require(json.Valid(raw), "bad JSON")
	decoder := json.NewDecoder(bytes.NewReader(raw))
	decoder.DisallowUnknownFields()
	must(decoder.Decode(&m))
	return m
}

func (site Site) load(plan layer) Mask {
	m := site.readMask(plan.key)
	require(m.Width == width && m.Height == height, "unexpected dimensions")
	require(m.Map == plan.key && m.Scenario == site.year && m.Version == 1, "wrong context")
	require(m.Base == plan.base && len(m.Cuts) == plan.additions, "unexpected cardinality")
	require((m.Reassign != nil) == (m.packID() == "world_compact_1619"), "unexpected reassignment")
	if row := m.Reassign; row != nil {
		require(row.ID > 0 && row.ID <= m.Base, "not an original province")
		require(tagPattern.MatchString(row.Owner), "invalid reassignment owner")
	}
	tags := map[string]bool{}
	for i, d := range m.Cuts {
		d.validate(m.Base+i+1, m.Base)
		require(!tags[d.Owner], "duplicate tag")
		tags[d.Owner] = true
	}
	return m
}

func (site Site) generate(plan layer) {
	m := site.load(plan)
	folder := filepath.Join(site.source, "maps", m.Map)
	maps := m.tables(folder)
	if m.Map == "world_compact" {
		// Compact has its own region grid. A nested pack must carry the same bytes.
		states := read(filepath.Join(folder, "source_states.png"))
		require(digest(states) == compactRegions, "unexpected Compact source_states.png")
		maps["source_states.png"] = states
	}
	maps["provinces.png"] = m.raster(read(filepath.Join(folder, "provinces.png")))
	other, extras := site.companions(m, maps)
	site.deliver(filepath.Join("maps", m.Map, m.Scenario), maps)
	site.deliver(other, extras)
}

func (site Site) companions(m Mask, maps Files) (string, Files) {
	pack := m.packID()
	if m.Scenario == early {
		folder := filepath.Join("history", "provinces", early, pack)
		return folder, Files{"95_districts.csv": m.assignments()}
	}
	// The 1986 faction takes its ground after scenario setup. Keep the parent
	// owner here and produce only the prepared crosswalk, no history overrides.
	d := m.Cuts[0]
	require(d.Parent == 8709 && d.Owner == "SLV", "wrong 1986 district")
	require(indexed(maps["ownership.csv"])[d.ID] == "SLV", "wrong 1986 owner")
	table := indexed(maps["definition.csv"])[d.ID]
	require(strings.HasSuffix(table, ";282;117"), "wrong 1986 region or nation")
	key := "world_standard-" + pack + ".json"
	return filepath.Join("common", "map_crosswalks"), Files{key: site.salvadorWalk(pack, maps)}
}

func (site Site) deliver(folder string, files Files) {
	names := make([]string, 0, len(files))
	for k := range files {
		names = append(names, k)
	}
	sort.Strings(names)
	for _, name := range names {
		rel := filepath.Join(folder, name)
		target := filepath.Join(site.output, rel)
		data := files[name]
		if !site.verify {
			create(target, data)
		}
		require(bytes.Equal(read(target), data), "mismatch "+rel)
		fmt.Printf("%s  %s\n", digest(data), filepath.ToSlash(rel))
	}
}

func create(name string, data []byte) {
	must(os.MkdirAll(filepath.Dir(name), 0755))
	file, err := os.OpenFile(name, os.O_CREATE|os.O_WRONLY|os.O_EXCL, 0644)
	if os.IsExist(err) {
		return // Caller checks exact bytes.
	}
	must(err)
	n, err := file.Write(data)
	must(err)
	must(file.Close())
	require(n == len(data), "short output")
}
