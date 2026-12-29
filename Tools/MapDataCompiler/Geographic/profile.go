package main

import (
	"bufio"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
)

func must(err error) {
	if err != nil {
		panic(err)
	}
}
func demand(ok bool, msg string, args ...any) {
	if !ok {
		panic(fmt.Sprintf(msg, args...))
	}
}
func bytesOf(file string) []byte { b, e := os.ReadFile(file); must(e); return b }
func integer(s string) int       { n, e := strconv.Atoi(s); must(e); return n }
func rows(file string, read func([]string)) {
	f, e := os.Open(file)
	must(e)
	defer f.Close()
	in := bufio.NewScanner(f)
	for in.Scan() {
		row := strings.TrimSpace(strings.TrimPrefix(in.Text(), "\ufeff"))
		if row == "" || strings.HasPrefix(row, "#") {
			continue
		}
		if strings.HasPrefix(row, "province;") || strings.HasPrefix(row, "province_id;") {
			continue
		}
		parts := strings.Split(row, ";")
		for i, s := range parts {
			parts[i] = strings.TrimSpace(s)
		}
		read(parts)
	}
	must(in.Err())
}
func plainJSON(file string, dest any) {
	lines := strings.Split(string(bytesOf(file)), "\n")
	for i, s := range lines {
		if strings.HasPrefix(strings.TrimSpace(s), "//") {
			lines[i] = ""
		}
	}
	must(json.Unmarshal([]byte(strings.Join(lines, "\n")), dest))
}

type Profile struct {
	MapID         string   `json:"map_id"`
	NameEN        string   `json:"name_en"`
	NameRU        string   `json:"name_ru"`
	DescriptionEN string   `json:"description_en"`
	DescriptionRU string   `json:"description_ru"`
	Target        int      `json:"target"`
	MinCells      int      `json:"min_cells"`
	Start         float64  `json:"fade_start"`
	End           float64  `json:"fade_end"`
	Polar         float64  `json:"polar_density"`
	Relax         int      `json:"relax"`
	Salt          int      `json:"salt"`
	LockWater     bool     `json:"lock_water"`
	JoinReefs     bool     `json:"join_reefs"`
	Protect       []int    `json:"protected_ids"`
	Epochs        []string `json:"epochs"`
}

func profile(file string) Profile {
	var c Profile
	dec := json.NewDecoder(strings.NewReader(string(bytesOf(file))))
	dec.DisallowUnknownFields()
	must(dec.Decode(&c))
	c.checkIdentity()
	c.checkLatitude()
	c.checkGeometry()
	for _, name := range c.Epochs {
		demand(regexp.MustCompile("^[a-zA-Z0-9_-]+$").MatchString(name), "bad epoch %q", name)
	}
	return c
}

func (c Profile) checkIdentity() {
	demand(regexp.MustCompile("^[a-z][a-z0-9_]{2,63}$").MatchString(c.MapID), "invalid map id")
	demand(c.NameEN != "" && c.NameRU != "" && c.DescriptionEN != "" && c.DescriptionRU != "", "provide bilingual names and descriptions")
	for _, id := range []string{"world_standard", "world_tactical", "world_compact"} {
		demand(c.MapID != id, "choose a new map id")
	}
	demand(c.Target > 0 && c.Target < 65536, "target not representable by ushort")
	demand((c.MapID == "world_geographic") == (c.Target == 34000), "world_geographic and its 34000 provinces must stay paired")
	for _, n := range []int{34140, 18493, 10370} {
		demand(c.Target != n, "choose a distinct province count")
	}
}

func (c Profile) checkLatitude() {
	demand(c.Start >= 15 && c.Start <= 89 && c.End <= 90 && c.Start < c.End, "invalid latitude interval")
	demand(c.Polar >= 1.0/16 && c.Polar <= 1, "polar density outside manifest limits")
}

func (c Profile) checkGeometry() {
	demand(c.MinCells >= 4 && c.MinCells <= 200, "bad minimum size")
	demand(c.Relax >= 1 && c.Relax <= 24, "bad relaxation count")
	demand(c.Salt >= 0 && c.Salt <= 1<<30, "bad salt")
}
func path(items ...string) string { return filepath.Join(items...) }
