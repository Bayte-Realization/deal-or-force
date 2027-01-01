// SPDX-License-Identifier: GPL-3.0-only
package main

import (
	"bytes"
	"fmt"
	"strconv"
	"strings"
)

// Standard is registered in MapCatalog rather than in a parent map.json.
// Unspecified build parameters inherit ProvinceBuildProfile.Standard.
const standard2024 = `{
  "id": "world_standard_2024",
  "name": "Standard World",
  "name_en": "Standard World",
  "name_ru": "Стандартный мир",
  "description": "Standard high-detail 34,138-province world map.",
  "description_en": "Standard high-detail 34,138-province world map.",
  "description_ru": "Стандартная детализированная карта мира (34 138 провинций).",
  "author": "Bayte Realization",
  "inherit_base_hydrology": true,
  "provinces": "provinces.png",
  "definition": "definition.csv",
  "ownership": "ownership.csv"
}
`

func (p coastPlan) manifest(source []byte) []byte {
	if p.family == standardFamily {
		return []byte(standard2024)
	}
	out := substitute(source, `"id": "`+p.family+`"`, `"id": "`+p.pack()+`"`)
	if p.family == "world_geographic" {
		for _, field := range []string{"description", "description_en"} {
			prefix := `"` + field + `": "`
			out = substitute(out, prefix+"34,000", prefix+"33,998")
		}
		out = substitute(out, `"description_ru": "34 000`, `"description_ru": "33 998`)
	}
	return out
}

func (p coastPlan) shifted(table []byte) []byte {
	// Keep comments, coordinate overrides, order and all unaffected rows.
	// An Antarctic district has no numeric owner row, even after moving.
	values := indexed(table)
	var out bytes.Buffer
	lines := strings.Split(strings.TrimSuffix(string(table), "\n"), "\n")
	for _, line := range lines {
		left, _, _ := strings.Cut(line, ";")
		id, _ := strconv.Atoi(left)
		switch id {
		case p.count - 1, p.count:
			continue
		case p.west, p.east:
			old := p.count - 1
			if id == p.east {
				old++
			}
			if values[old] != "" {
				fmt.Fprintf(&out, "%d;%s\n", id, values[old])
			}
		default:
			out.WriteString(line)
			out.WriteByte('\n')
		}
	}
	return out.Bytes()
}

func (p coastPlan) owners(originals Files) []byte {
	rows := indexed(originals["ownership.csv"])
	require(rows[p.main] == "ABK", "unexpected coastal holder")
	require(rows[p.west] == "GEO" && rows[p.east] == "GEO", "unexpected coastal source")
	owner := map[string]string{standardFamily: "DEU", "world_compact": "MDV", "world_tactical": "MDV"}[p.family]
	require(rows[p.count-1] == owner && rows[p.count] == owner, "unexpected final owners")
	out := p.shifted(originals["ownership.csv"])
	if p.family == standardFamily {
		// A packaged ownership.csv replaces the base folder. Retain all other
		// point rules. Both former coastal points are already part of ABK.
		extra := originals["extra"]
		require(digest(extra) == "1867edf618e7aec25de311890b78795cb8aa62822db311144b9c4f7a8f241bf5", "review Standard point rules")
		for _, line := range bytes.Split(extra, []byte{'\n'}) {
			if len(line) > 0 && line[0] == '@' {
				out = append(out, line...)
				out = append(out, '\n')
			}
		}
	}
	return out
}

func (p coastPlan) reindex(originals Files) Files {
	files := Files{
		"provinces.png":  p.union(originals["provinces.png"]),
		"definition.csv": p.shifted(originals["definition.csv"]),
		"ownership.csv":  p.owners(originals),
		"map.json":       p.manifest(originals["map.json"]),
	}
	if raw := originals["source_states.png"]; raw != nil {
		files["source_states.png"] = raw
	}
	return files
}
