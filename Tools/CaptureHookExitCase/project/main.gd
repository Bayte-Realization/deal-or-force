extends Node
# Shows an empty window for DOF_MINIMAL_SECONDS (default 12), then quits the ordinary way.
var _elapsed := 0.0
var _limit := 12.0

func _ready() -> void:
	if OS.has_environment("DOF_MINIMAL_SECONDS"):
		_limit = float(OS.get_environment("DOF_MINIMAL_SECONDS"))
	print("MINIMAL start driver=", RenderingServer.get_current_rendering_driver_name(), " method=", RenderingServer.get_current_rendering_method(), " seconds=", _limit)

func _process(delta: float) -> void:
	_elapsed += delta
	if _elapsed >= _limit:
		set_process(false)
		print("MINIMAL quitting normally frames=", Engine.get_frames_drawn())
		get_tree().quit()
