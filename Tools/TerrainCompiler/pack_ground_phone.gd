extends SceneTree
# Packs the two ground pictures for a phone's video card and writes ground_phone.bin.
# Run by bake_ground_phone.py with the editor build of Godot, which carries the encoders:
#   godot --headless --path <empty project> --script pack_ground_phone.gd -- \
#       <light.png> <colour.png> <out.bin> <bytes of ground_light source> <bytes of ground_color source> #       [astc|etc2] [<light chain: raw grey bytes of every level, largest first, down to one texel>]
#
# The file (little-endian), read by Scripts/Presentation/PhoneGroundFile.cs:
#   u32 'DOFG', u32 version 1, i64 colour source bytes, i64 light source bytes, u32 pictures
#   per picture: u32 kind (0 colour, 1 light), u32 format (1 ETC2 RGB8, 2 ETC2 R11, 3 ASTC 8x8),
#                u32 width, u32 height, u32 levels, u32 bytes of each level, u32 bytes in all, the levels
# The levels are the engine's own mipmap chain, largest first, so a device short of memory can
# start from the second one and hold a quarter.

const KIND_COLOUR := 0
const KIND_LIGHT := 1
const CODE_ETC2_RGB8 := 1
const CODE_ETC2_R11 := 2
const CODE_ASTC_8X8 := 3

func fail(why: String) -> void:
	printerr("pack_ground_phone: " + why)
	quit(1)

func level_sizes(image: Image) -> PackedInt32Array:
	var sizes := PackedInt32Array()
	var total := image.get_data().size()
	var levels := image.get_mipmap_count() + 1
	for level in range(levels):
		var from := image.get_mipmap_offset(level)
		var to := total if level == levels - 1 else image.get_mipmap_offset(level + 1)
		sizes.append(to - from)
	return sizes

func write_picture(file: FileAccess, kind: int, code: int, image: Image) -> void:
	var sizes := level_sizes(image)
	var data := image.get_data()
	file.store_32(kind)
	file.store_32(code)
	file.store_32(image.get_width())
	file.store_32(image.get_height())
	file.store_32(sizes.size())
	for size in sizes:
		file.store_32(size)
	file.store_32(data.size())
	file.store_buffer(data)
	print("  kind %d code %d %dx%d levels %d bytes %d (%.2f MiB)" % [kind, code, image.get_width(), image.get_height(), sizes.size(), data.size(), data.size() / 1048576.0])

func _init() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() < 5:
		fail("five arguments are needed")
		return
	var light := Image.load_from_file(args[0])
	var colour := Image.load_from_file(args[1])
	if light == null or colour == null or light.is_empty() or colour.is_empty():
		fail("a picture could not be read")
		return
	light.convert(Image.FORMAT_L8)
	colour.convert(Image.FORMAT_RGB8)
	if args.size() > 6 and args[6] != "":
		# The far light: every level lit at its own scale, where generate_mipmaps would average.
		var chain := FileAccess.get_file_as_bytes(args[6])
		light.generate_mipmaps()
		if chain.size() != light.get_data().size():
			fail("the light's chain is %d bytes and the engine wants %d" % [chain.size(), light.get_data().size()])
			return
		light = Image.create_from_data(light.get_width(), light.get_height(), true, Image.FORMAT_L8, chain)
	else:
		light.generate_mipmaps()
	colour.generate_mipmaps()

	# One grey channel packs well into 8x8 blocks: two bits a point. Which argument gives 8x8 has
	# differed between engine builds, so both are tried and the format that comes out is checked.
	var packed_light: Image = null
	if args.size() > 5 and args[5] == "etc2":
		packed_light = light.duplicate()
		packed_light.compress_from_channels(Image.COMPRESS_ETC2, Image.USED_CHANNELS_R)
		if packed_light.get_format() != Image.FORMAT_ETC2_R11:
			fail("the light did not come out as ETC2 R11")
			return
	else:
		for block in [Image.ASTC_FORMAT_8x8, Image.ASTC_FORMAT_4x4]:
			var attempt: Image = light.duplicate()
			attempt.compress(Image.COMPRESS_ASTC, Image.COMPRESS_SOURCE_GENERIC, block)
			if attempt.get_format() == Image.FORMAT_ASTC_8x8:
				packed_light = attempt
				break
		if packed_light == null:
			fail("this engine build gives no ASTC 8x8 for one channel")
			return
	colour.compress_from_channels(Image.COMPRESS_ETC2, Image.USED_CHANNELS_RGB)
	if colour.get_format() != Image.FORMAT_ETC2_RGB8:
		fail("the colour did not come out as ETC2 RGB8")
		return
	if not packed_light.has_mipmaps() or not colour.has_mipmaps():
		fail("the encoder dropped the mipmaps")
		return

	var file := FileAccess.open(args[2], FileAccess.WRITE)
	if file == null:
		fail("cannot write " + args[2])
		return
	file.store_32(0x47464F44) # DOFG
	file.store_32(1)
	file.store_64(int(args[4]))
	file.store_64(int(args[3]))
	file.store_32(2)
	write_picture(file, KIND_COLOUR, CODE_ETC2_RGB8, colour)
	write_picture(file, KIND_LIGHT, CODE_ETC2_R11 if packed_light.get_format() == Image.FORMAT_ETC2_R11 else CODE_ASTC_8X8, packed_light)
	file.close()
	print("pack_ground_phone: wrote " + args[2])
	quit(0)
