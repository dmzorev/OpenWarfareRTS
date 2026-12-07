extends SceneTree

func _initialize() -> void:
	capture.call_deferred()

func capture() -> void:
	var dimensions := OS.get_environment("OPENRTS_MAP_IMAGE_SIZE").split("x")
	var viewport := SubViewport.new()
	viewport.size = Vector2i(dimensions[0].to_int(), dimensions[1].to_int())
	viewport.own_world_3d = true
	viewport.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	root.add_child(viewport)
	var scene := load("res://Main.tscn").instantiate() as Node3D
	viewport.add_child(scene)

	var camera := viewport.get_camera_3d()
	var bounds := terrain_bounds(scene)
	if camera == null or bounds.size.x <= 0 or bounds.size.z <= 0:
		fail("Could not load a sandbox map with drawable terrain.")
		return
	# Let the sandbox publish its starting actors before freezing camera controls.
	await create_timer(0.65).timeout
	scene.process_mode = Node.PROCESS_MODE_DISABLED
	for child in scene.get_children():
		if child is CanvasLayer:
			child.hide()
	var selection := scene.get_node_or_null("Selection") as Node3D
	if selection != null:
		selection.hide()

	if not frame_map(camera, bounds, viewport.size):
		fail("The map did not fit inside the capture margin.")
		return
	await RenderingServer.frame_post_draw
	var image := viewport.get_texture().get_image()
	if not check_image(image):
		fail("The image was empty or terrain touched the capture border.")
		return
	var result := image.save_png(OS.get_environment("OPENRTS_MAP_IMAGE_PATH"))
	if result != OK:
		fail("Could not save the map PNG: " + error_string(result))
		return
	quit()

func terrain_bounds(scene: Node3D) -> AABB:
	var relief := scene.get_node_or_null("RaisedTerrain") as MeshInstance3D
	if relief != null:
		return relief.global_transform * relief.get_aabb()
	var tiles := scene.get_node_or_null("TerrainTiles")
	var bounds := AABB()
	if tiles != null:
		for layer in tiles.get_children():
			if layer is MultiMeshInstance3D and layer.multimesh.visible_instance_count > 0:
				var layer_bounds: AABB = layer.global_transform * layer.get_aabb()
				bounds = bounds.merge(layer_bounds) if bounds.has_surface() else layer_bounds
	return bounds

func frame_map(camera: Camera3D, bounds: AABB, size: Vector2i) -> bool:
	var right := camera.global_basis.x
	var up := camera.global_basis.y
	var back := camera.global_basis.z
	var low := Vector2(INF, INF)
	var high := Vector2(-INF, -INF)
	for i in range(8):
		var point := bounds.get_endpoint(i)
		var projected := Vector2(point.dot(right), point.dot(up))
		low = low.min(projected)
		high = high.max(projected)

	var extents := high - low
	var center := (low + high) * 0.5
	var focus := right * center.x + up * center.y + back * bounds.get_center().dot(back)
	var distance := bounds.size.length() + 10.0
	camera.keep_aspect = Camera3D.KEEP_HEIGHT
	camera.size = maxf(extents.y, extents.x * size.y / size.x) * 1.075
	camera.far = maxf(camera.far, 2.0 * distance)
	camera.global_position = focus + back * distance

	var safe_area := Rect2(Vector2.ZERO, Vector2(size)).grow(-4.0)
	for i in range(8):
		if not safe_area.has_point(camera.unproject_position(bounds.get_endpoint(i))):
			return false
	return true

func check_image(image: Image) -> bool:
	var size := image.get_size()
	var background := image.get_pixel(0, 0)
	if image.get_pixelv(size / 2).is_equal_approx(background):
		return false
	for x in range(0, size.x, 4):
		if not image.get_pixel(x, 2).is_equal_approx(background) or not image.get_pixel(x, size.y - 3).is_equal_approx(background):
			return false
	for y in range(0, size.y, 4):
		if not image.get_pixel(2, y).is_equal_approx(background) or not image.get_pixel(size.x - 3, y).is_equal_approx(background):
			return false
	return true

func fail(message: String) -> void:
	push_error(message)
	quit(1)
