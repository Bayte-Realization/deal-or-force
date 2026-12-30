package main

import (
	"bytes"
	"image"
	"image/png"
)

// Same injective province palette as Tools/MapDataCompiler/Geographic.
func colour(id int) uint32 {
	return (uint32(id) * 0x9e3779b1) & 0xffffff
}

func original(blob []byte) *image.RGBA {
	config, err := png.DecodeConfig(bytes.NewReader(blob))
	must(err)
	require(config.Width == width && config.Height == height, "unexpected source raster")
	img, err := png.Decode(bytes.NewReader(blob))
	must(err)
	surface, ok := img.(*image.RGBA)
	require(ok && surface.Opaque(), "expected opaque RGB identifiers")
	return surface
}

func (d District) replace(run []int, grid *image.RGBA) {
	require(len(run) == 2, "invalid run")
	start, n := run[0], run[1]
	require(start >= 0 && start < width*height, "invalid cell")
	require(n > 0 && n <= width-start%width, "run crosses row")
	old, next := colour(d.Parent), colour(d.ID)
	pos := grid.PixOffset(start%width, start/width)
	for j := 0; j < n; j++ {
		row := grid.Pix[pos+4*j : pos+4*j+4]
		label := uint32(row[0])<<16 | uint32(row[1])<<8 | uint32(row[2])
		require(label == old, "wrong parent or overlapping run")
		row[0], row[1], row[2] = byte(next>>16), byte(next>>8), byte(next)
	}
}

func (m Mask) raster(blob []byte) []byte {
	require(digest(blob) == m.SHA, "source raster checksum mismatch")
	grid := original(blob)
	for _, cut := range m.Cuts {
		for _, run := range cut.Runs {
			cut.replace(run, grid)
		}
	}
	var buf bytes.Buffer
	must(png.Encode(&buf, grid))
	return buf.Bytes()
}
