// SPDX-License-Identifier: GPL-3.0-only
package main

import (
	"bytes"
	"testing"
)

func TestCoastKeepsConsecutiveNumbers(t *testing.T) {
	for _, plan := range coastPlans {
		seen := make([]int, plan.count-1)
		for id := 1; id <= plan.count; id++ {
			seen[plan.renamed(id)]++
		}
		checkCoastCoverage(t, plan, seen)
		if plan.renamed(plan.count-1) != plan.west || plan.renamed(plan.count) != plan.east {
			t.Fatalf("%s tail order changed", plan.family)
		}
	}
}

func checkCoastCoverage(t *testing.T, plan coastPlan, seen []int) {
	t.Helper()
	for id, n := range seen[1:] {
		want := 1
		if id+1 == plan.main {
			want = 3
		}
		if n != want {
			t.Fatalf("%s id %d covers %d old districts", plan.family, id+1, n)
		}
	}
}

func TestCoastKeepsTailColoursAndPointRows(t *testing.T) {
	plan := coastPlan{count: 7, west: 2, east: 4, main: 1}
	definition := []byte("rgb\n1;1;2;3;1711;259\n2;4;5;6;125;61\n3;0;0;7;1;2\n4;7;8;9;125;61\n5;0;6;7;1;2\n6;241;54;236;351;50\n7;40;176;157;351;50\n")
	want := []byte("rgb\n1;1;2;3;1711;259\n2;241;54;236;351;50\n3;0;0;7;1;2\n4;40;176;157;351;50\n5;0;6;7;1;2\n")
	if !bytes.Equal(plan.shifted(definition), want) {
		t.Fatal("Berlin's manually assigned RGBs were not preserved")
	}
	unheld := []byte("header\n1;ABK\n2;GEO\n3;MEX\n4;GEO\n@33.66,21.91;none\n")
	if !bytes.Equal(plan.shifted(unheld), []byte("header\n1;ABK\n3;MEX\n@33.66,21.91;none\n")) {
		t.Fatal("an Antarctic province acquired an owner, or a point rule was lost")
	}
}

func TestCoastFingerprintIncludesZeros(t *testing.T) {
	cells := []uint16{0, 1, 2, 3, 4, 0, 2}
	regions := []jurisdiction{{}, {1, 0}, {125, 61}, {1711, 259}, {65535, 0}}
	if regionHash(cells, regions) != 10795234131693515111 {
		t.Fatal("unexpected region fingerprint byte order or coverage")
	}
}
