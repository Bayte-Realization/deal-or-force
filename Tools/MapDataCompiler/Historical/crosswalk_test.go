package main

import (
	"bytes"
	"testing"
)

func TestCrosswalkTiesAndDirection(t *testing.T) {
	// Source 1 splits evenly. Target 2 receives equal votes from 1 and 2.
	old := []uint16{1, 1, 1, 1, 2, 2, 3, 0, 3}
	next := []uint16{2, 2, 1, 1, 2, 2, 1, 2, 0}
	expected := []byte{
		3, 0, 0, 0, 0, 0, 1, 0, 1, 0,
		4, 0, 0, 0, 0, 0, 1, 0, 2, 0, 1, 0,
	}
	if got := walkTables(old, next, 3, 2); !bytes.Equal(got, expected) {
		t.Fatalf("unexpected DOFXWALK1 bytes: %x", got)
	}
}

func TestCrosswalkNormalizesOnlyCSV(t *testing.T) {
	original := Files{"provinces.png": []byte("first"), "definition.csv": []byte("source;A\r\n")}
	target := Files{"provinces.png": []byte("second"), "definition.csv": []byte("target;B\n")}
	const expected = "AF50008EA5E5A89D843511893D12BC330B4C40233752E4F0A49500B8EF260027"
	if got := inputSHA(original, target); got != expected {
		t.Fatalf("unexpected inputs digest: %s", got)
	}
	target["definition.csv"] = []byte("target;B\r\n")
	if inputSHA(original, target) != expected {
		t.Fatal("changing the target CSV line endings changed the digest")
	}
}

func TestSalvadorUsesBothWholeDistricts(t *testing.T) {
	old, next := make([]uint16, 175), make([]uint16, 175)
	for i := 0; i < 174; i++ {
		old[i] = []uint16{29478, 29525}[i%2]
		next[i] = 10371
	}
	old[174], next[174] = 29312, 8709
	if !matchesSalvador(old, next) {
		t.Fatal("rejected the exact union")
	}
	next[0], next[174] = next[174], next[0]
	if matchesSalvador(old, next) {
		t.Fatal("accepted a different cut with the same area")
	}
}
