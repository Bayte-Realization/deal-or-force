package main

import (
	"bytes"
	"encoding/json"
	"fmt"
	"path/filepath"
	"strconv"
	"strings"
)

func substitute(doc []byte, before, after string) []byte {
	require(bytes.Count(doc, []byte(before)) == 1, "ambiguous metadata field")
	result := bytes.Replace(doc, []byte(before), []byte(after), 1)
	require(json.Valid(result), "invalid metadata")
	return result
}

func indexed(rows []byte) map[int]string {
	require(bytes.HasSuffix(rows, []byte("\n")), "expected newline")
	byID := map[int]string{}
	for _, line := range strings.Split(string(rows), "\n") {
		id, values, _ := strings.Cut(strings.TrimSuffix(line, "\r"), ";")
		n, err := strconv.Atoi(id)
		if err != nil {
			continue
		}
		require(n > 0 && byID[n] == "" && values != "", "invalid numeric row")
		byID[n] = values
	}
	return byID
}

func (m Mask) extend(table []byte, isDefinition bool) []byte {
	rows := indexed(table)
	var suffix strings.Builder
	for _, cut := range m.Cuts {
		values := rows[cut.Parent]
		require(values != "", "missing source district")
		if isDefinition {
			values = cut.definition(values)
		}
		fmt.Fprintf(&suffix, "%d;%s\n", cut.ID, values)
	}
	return append(table, suffix.String()...)
}

func (d District) definition(raw string) string {
	values := strings.Split(raw, ";")
	require(len(values) == 5 && values[3] != "0" && values[4] != "0", "unexpected definition")
	rgb := colour(d.ID)
	return fmt.Sprintf("%d;%d;%d;%s;%s", rgb>>16, (rgb>>8)&255, rgb&255, values[3], values[4])
}

func (m Mask) assignments() []byte {
	var buf strings.Builder
	buf.WriteString("province;owner;controller\n")
	for _, r := range m.Cuts {
		fmt.Fprintf(&buf, "%d;%s;%s\n", r.ID, r.Owner, r.Controller)
	}
	if row := m.Reassign; row != nil {
		fmt.Fprintf(&buf, "%d;%s;%s\n", row.ID, row.Owner, row.Owner)
	}
	return []byte(buf.String())
}

func (m Mask) tables(folder string) Files {
	load := func(name string) []byte { return read(filepath.Join(folder, name)) }
	original := "\"id\": \"" + m.Map + "\""
	renamed := "\"id\": \"" + m.Map + "_" + year + "\""
	count := func(n int) string { return fmt.Sprintf("\"provinces\": %d", n) }
	return Files{
		"definition.csv":         m.extend(load("definition.csv"), true),
		"ownership.csv":          m.extend(load("ownership.csv"), false),
		"region_fingerprint.txt": load("region_fingerprint.txt"),
		"map.json":               substitute(load("map.json"), original, renamed),
		"compiled.json":          substitute(load("compiled.json"), count(m.Base), count(m.Base+len(m.Cuts))),
	}
}
