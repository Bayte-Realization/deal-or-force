extends SceneTree
# Packs the three project files into the .pck the release template looks for beside itself.
func _initialize() -> void:
	var out := OS.get_environment("DOF_MINIMAL_PCK")
	var packer := PCKPacker.new()
	var result := packer.pck_start(out)
	for name in ["project.godot", "main.tscn", "main.gd"]:
		result = maxi(result, packer.add_file("res://" + name, ProjectSettings.globalize_path("res://" + name)))
	result = maxi(result, packer.flush())
	print("MINIMAL_PACK result=", result, " file=", out)
	quit(result)
