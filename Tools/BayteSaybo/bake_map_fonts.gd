# SPDX-License-Identifier: GPL-3.0-only
extends SceneTree
## Build just the two built-in map faces. Other characters are still drawn on demand.
## Run with Godot 4.8 headless in an empty scratch project. Pass the game's root
## and an existing empty output folder after --. Keep the OFL files with the fonts.

# Frequent country letters come first. The map draws each name in page groups.
const LATIN := " EAIONRSTLDCUMPGHYBFKZWVXJQ"
const CYRILLIC := "ОАИНРЕСТКЛВЯДПУМЗГБЫЬХЧЙЦЮШЖЭФЩЁЪ"
const SEPARATORS := "-.'’&,()0123456789"
const SAMPLE := "Россия Łódź Côte d’Ivoire Кишинёв Yerevan Weißwasser Москва"
const RANGE := 40

func _initialize() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 2 or not DirAccess.dir_exists_absolute(args[1]):
		push_error("Expected game root and empty output folder")
		quit(2)
		return
	var cases := [
		["Regular", 48, LATIN + CYRILLIC + LATIN.to_lower() + CYRILLIC.to_lower() + SEPARATORS + "áàâäãåçéèêëíìîïñóòôöõøúüýşğİıčćšžłńřūășț"],
		["SemiBold", 64, LATIN + CYRILLIC + SEPARATORS + "ÁÀÂÄÃÅÇÉÈÊËÍÌÎÏÑÓÒÔÖÕØÚÜÝŞĞİČĆŠŽŁŃŘŪĂȘȚ"]
	]
	for item in cases:
		var file := "BayteSaybo-%s" % item[0]
		var source := args[0].path_join("game/fonts").path_join(file + ".ttf")
		var dest := args[1].path_join("%s-%s.res" % [file, item[1]])
		if not bake(source, dest, item[1], item[2]):
			push_error("Unable to bake " + file)
			quit(1)
			return
	quit(0)

func bake(source: String, dest: String, size: int, alphabet: String) -> bool:
	var original := FontFile.new()
	if FileAccess.file_exists(dest) or original.load_dynamic_font(source) != OK:
		return false
	original.multichannel_signed_distance_field = true
	original.msdf_pixel_range = RANGE
	original.msdf_size = size
	var px := Vector2i(size, 0)
	for letter in alphabet:
		var scalar := letter.unicode_at(0)
		if original.has_char(scalar):
			original.render_range(0, px, scalar, scalar)
	var count := original.get_glyph_list(0, px).size()
	if count < 55 or ResourceSaver.save(original, dest, ResourceSaver.FLAG_COMPRESS) != OK:
		return false
	var loaded := ResourceLoader.load(dest, "FontFile", ResourceLoader.CACHE_MODE_IGNORE) as FontFile
	if loaded == null or loaded.data != original.data or loaded.get_glyph_list(0, px).size() != count:
		return false
	for text in [alphabet, SAMPLE, "Киев", "España", "Ostrava"]:
		if original.get_string_size(text) != loaded.get_string_size(text):
			return false
	print("MAP_FONT face=", dest.get_file(), " glyphs=", count, " input=", FileAccess.get_sha256(source))
	return true
