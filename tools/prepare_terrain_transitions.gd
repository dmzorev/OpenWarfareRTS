extends SceneTree
## Build the two authoring projections and the runtime textures from the existing terrain art.

const SIDE := 64
const COLUMNS := 16
const GUTTER := 2
const ROOT := "res://resources/terrain/"
const CORNERS := ["top_left_corner", "top_right_corner", "bottom_right_corner", "bottom_left_corner"]
const DIAMOND_CORNERS := ["top_corner", "right_corner", "bottom_corner", "left_corner"]
const EXTRA_GROUND := ["road", "forest", "mountains", "mud", "water", "swamp", "concrete"]
const TERRAIN_SWATCHES := {
	"water": "Color(0.25, 0.48, 0.68, 1)",
	"grass": "Color(0.33, 0.5, 0.25, 1)",
	"mud": "Color(0.55, 0.37, 0.23, 1)",
	"concrete": "Color(0.61, 0.60, 0.56, 1)",
}
var first := "grass"
var second := "mud"
var terrain_id := "grass"
var prefix := "grass-mud"
var angular := false

func _initialize():
	var args := OS.get_cmdline_user_args()
	if args == PackedStringArray(["--artwork"]):
		quit(prepare_artwork())
		return
	if args == PackedStringArray(["--highway"]):
		quit(prepare_highway())
		return
	if args == PackedStringArray(["--dry-ground"]):
		quit(prepare_dry_ground())
		return
	var uneven := args.has("--rough")
	if uneven:
		args.remove_at(args.find("--rough"))
	var style := args.find("--angular")
	if style >= 0:
		angular = true
		args.remove_at(style)
	var id := RegEx.create_from_string("^[a-z][a-z0-9-]*$")
	if args.size() == 1 or args.size() > 3:
		push_error("Usage: prepare_terrain_transitions.gd -- [--angular|--rough] [first-texture second-texture [terrain-id]]")
		quit(1)
		return
	if not args.is_empty():
		first = args[0]
		second = args[1]
		terrain_id = args[2] if args.size() == 3 else first
	if first == second or id.search(first) == null or id.search(second) == null or id.search(terrain_id) == null:
		push_error("Specify two distinct texture IDs and an optional gameplay terrain ID.")
		quit(1)
		return
	prefix = first + "-" + second
	var first_image := load_ground(first)
	var second_image := load_ground(second)
	if first_image == null or second_image == null or not FileAccess.file_exists(ROOT + first + ".tres") or not FileAccess.file_exists(ROOT + second + ".tres"):
		push_error("Each source texture needs an assets/terrain PNG and a resources/terrain texture resource.")
		quit(1)
		return

	var ground: Array[Image] = []
	for index in range(36):
		ground.append(blend_tile(first_image, second_image, index, false, uneven))
	if prefix == "grass-mud":
		for extra in EXTRA_GROUND:
			var image := load_ground(extra)
			if image == null:
				push_error("Missing starter terrain texture: " + extra)
				quit(1)
				return
			ground.append(image)
	var square_size := Vector2i(SIDE, SIDE)
	var diamond_size := Vector2i(SIDE, SIDE / 2)
	var square := "res://assets/terrain/" + prefix + "-top-down.png"
	var diamond := "res://assets/terrain/" + prefix + "-isometric.png"
	if write_atlas(square, ground, square_size, false) != OK or write_atlas(diamond, ground, diamond_size, true) != OK:
		push_error("Failed to save terrain transition atlases.")
		quit(1)
		return
	var tileset_name := first.capitalize().replace(" ", "") + second.capitalize().replace(" ", "")
	write_tileset(tileset_name + "TopDown", square, square_size, false, ground.size())
	write_tileset(tileset_name + "Isometric", diamond, diamond_size, true, ground.size())
	for index in range(36):
		if index == 0 or index == 31:
			continue
		var origin := tile_origin(index, square_size)
		save_text(ROOT + visual_id(index) + ".tres",
			'[gd_resource type="AtlasTexture" format=3]\n\n[ext_resource type="Texture2D" path="%s" id="1"]\n\n'
			% square + '[resource]\natlas = ExtResource("1")\nregion = Rect2(%d, %d, %d, %d)\nfilter_clip = true\n'
			% [origin.x, origin.y, SIDE, SIDE])
	print("Prepared ", prefix, " transitions with TerrainId ", terrain_id, " for square and Diamond Down tiles.")
	quit()

func load_ground(id: String) -> Image:
	var image := Image.load_from_file(ProjectSettings.globalize_path("res://assets/terrain/" + id + ".png"))
	if image == null or image.is_empty():
		return null
	image.resize(SIDE, SIDE, Image.INTERPOLATE_LANCZOS)
	image.convert(Image.FORMAT_RGBA8)
	return image

func prepare_artwork() -> Error:
	var grass := load_ground("grass")
	var concrete := load_ground("concrete")
	if grass == null or concrete == null:
		return ERR_FILE_NOT_FOUND
	var atlas_path := "res://assets/terrain/grass-concrete-rounded.png"
	var tiles: Array[Image] = []
	for index in range(32):
		tiles.append(blend_tile(grass, concrete, index, true))
	var size := Vector2i(SIDE, SIDE)
	var error := write_atlas(atlas_path, tiles, size, false)
	if error != OK:
		return error
	for index in range(1, 31):
		var origin := tile_origin(index, size)
		save_text(ROOT + "grass-concrete-rounded-%02d.tres" % index,
			'[gd_resource type="AtlasTexture" format=3]\n\n[ext_resource type="Texture2D" path="%s" id="1"]\n\n'
			% atlas_path + '[resource]\natlas = ExtResource("1")\nregion = Rect2(%d, %d, %d, %d)\nfilter_clip = true\n'
			% [origin.x, origin.y, SIDE, SIDE])
	for id in ["grass-dry", "grass-clover"]:
		var tile := grass.duplicate() as Image
		var dry: bool = id == "grass-dry"
		for y in range(SIDE):
			for x in range(SIDE):
				var u := float(x) / (SIDE - 1)
				var v := float(y) / (SIDE - 1)
				var edge := minf(minf(u, 1.0 - u), minf(v, 1.0 - v))
				var t := smoothstep(0.06, 0.30, edge)
				var pattern := sin(13.0 * u + 7.0 * v) * cos(10.0 * v - 4.0 * u)
				var color := grass.get_pixel(x, y)
				var tint := Color(0.52, 0.48, 0.23) if dry else Color(0.28, 0.37, 0.13)
				tile.set_pixel(x, y, color.lerp(tint, t * (0.18 + 0.14 * pattern)))
		var path := "res://assets/terrain/%s.png" % id
		error = tile.save_png(path)
		if error != OK:
			return error
		save_text(ROOT + id + ".tres",
			'[gd_resource type="AtlasTexture" format=3]\n\n[ext_resource type="Texture2D" path="%s" id="1"]\n\n[resource]\natlas = ExtResource("1")\n' % path)
	return OK

func blend_tile(base: Image, overlay: Image, index: int, road_verge := false, uneven := false) -> Image:
	var result := Image.create_empty(SIDE, SIDE, false, Image.FORMAT_RGBA8)
	for y in range(SIDE):
		for x in range(SIDE):
			# Sample the actual edge values so adjacent terrain patterns agree along a shared edge.
			var u := float(x) / (SIDE - 1)
			var v := float(y) / (SIDE - 1)
			var field := patch_field(index & 15, index >= 16, u, v) if index < 32 else diagonal_field(index - 32, u, v)
			var bitmask := index & 15
			if uneven and index < 32 and bitmask not in [0, 15]:
				var edge := minf(minf(u, 1.0 - u), minf(v, 1.0 - v))
				field += smoothstep(0.0, 0.21, edge) * (0.13 * sin(29.0 * u + 17.0 * v) + 0.08 * cos(19.0 * u - 31.0 * v))
			if road_verge and bitmask in [3, 6, 9, 12]:
				var horizontal := bitmask == 3 or bitmask == 12
				var along := u if horizontal else v
				var across := v if horizontal else u
				var toward_concrete := 1.0 - 2.0 * across if bitmask == 3 or bitmask == 9 else 2.0 * across - 1.0
				var bias := 0.14 if index >= 16 else -0.14
				field = toward_concrete + sin(PI * along) * (bias + 0.045 * sin(TAU * along + 0.8))
			var color := base.get_pixel(x, y).lerp(overlay.get_pixel(x, y), smoothstep(-0.12, 0.12, field))
			if road_verge and bitmask != 0 and bitmask != 15:
				var edge := minf(minf(u, 1.0 - u), minf(v, 1.0 - v))
				var gravel := (1.0 - smoothstep(0.06, 0.28, absf(field))) * smoothstep(0.0, 0.17, edge)
				color = color.lerp(Color(0.51, 0.47, 0.32), gravel * 0.3)
			result.set_pixel(x, y, color)
	return result

func prepare_highway() -> Error:
	var concrete := load_ground("concrete")
	if concrete == null:
		return ERR_FILE_NOT_FOUND
	var error := prepare_narrow_highway(concrete, "highway", "Highway", false)
	if error == OK:
		error = prepare_narrow_highway(concrete, "highway-marked", "HighwayMarked", true)
	if error == OK:
		error = prepare_wide_highway(concrete)
	return prepare_bevels(concrete) if error == OK else error

func prepare_narrow_highway(concrete: Image, marker: String, tile_set: String, marked: bool) -> Error:
	var square := "res://assets/terrain/%s-top-down.png" % marker
	var diamond := "res://assets/terrain/%s-isometric.png" % marker
	var ground: Array[Image] = []
	for links in range(16):
		ground.append(highway_tile(concrete, links, marked))
	var size := Vector2i(SIDE, SIDE)
	var error := write_atlas(square, ground, size, false)
	if error != OK:
		return error
	error = write_atlas(diamond, ground, Vector2i(SIDE, SIDE / 2), true)
	if error != OK:
		return error
	for links in range(16):
		var origin := tile_origin(links, size)
		write_runtime_tile("%s-%02d" % [marker, links], square, origin)
	write_highway_tileset(tile_set + "TopDown", square, size, false, marker)
	write_highway_tileset(tile_set + "Isometric", diamond, Vector2i(SIDE, SIDE / 2), true, marker)
	return OK

func prepare_dry_ground() -> Error:
	for brush in [
		["sand", "mud", Color("#b38e58"), 0.68],
		["sand-ramp", "rock-ramp", Color("#c4a06a"), 0.58],
		["salt-crust", "mud", Color("#c4b998"), 0.86],
	]:
		var id: String = brush[0]
		var image := load_ground(brush[1])
		if image == null:
			return ERR_FILE_NOT_FOUND
		var tint: Color = brush[2]
		var blend: float = brush[3]
		for y in range(SIDE):
			for x in range(SIDE):
				var source := image.get_pixel(x, y)
				var highlight := (source.get_luminance() - 0.42) * 0.48
				var color := tint.lightened(highlight) if highlight > 0 else tint.darkened(-highlight)
				image.set_pixel(x, y, source.lerp(color, blend))
		var path := "res://assets/terrain/" + id + ".png"
		var error := image.save_png(path)
		if error != OK:
			return error
		write_runtime_tile(id, path, Vector2i.ZERO)
	return OK

func write_runtime_tile(id: String, atlas: String, origin: Vector2i):
	save_text(ROOT + id + ".tres",
		'[gd_resource type="AtlasTexture" format=3]\n\n[ext_resource type="Texture2D" path="%s" id="1"]\n\n'
		% atlas + '[resource]\natlas = ExtResource("1")\nregion = Rect2(%d, %d, %d, %d)\nfilter_clip = true\n'
		% [origin.x, origin.y, SIDE, SIDE])

func highway_pavement(base: Color) -> Color:
	return base.lerp(Color(0.26, 0.29, 0.31), 0.76)

func prepare_wide_highway(concrete: Image) -> Error:
	var square := "res://assets/terrain/highway-wide-top-down.png"
	var diamond := "res://assets/terrain/highway-wide-isometric.png"
	var size := Vector2i(SIDE, SIDE)
	var ground: Array[Image] = []
	for markings in [0, 1, 2, 4, 5, 8, 10]:
		for links in range(16):
			if (links & markings) != markings:
				continue
			write_runtime_tile("highway-wide-%02d-%02d" % [links, markings], square, tile_origin(ground.size(), size))
			ground.append(wide_highway_tile(concrete, links, markings))
	var error := write_atlas(square, ground, size, false)
	if error != OK:
		return error
	error = write_atlas(diamond, ground.slice(0, 16), Vector2i(SIDE, SIDE / 2), true)
	if error != OK:
		return error
	write_highway_tileset("HighwayWideTopDown", square, size, false, "highway-wide")
	write_highway_tileset("HighwayWideIsometric", diamond, Vector2i(SIDE, SIDE / 2), true, "highway-wide")
	return OK

func wide_highway_tile(concrete: Image, links: int, markings: int) -> Image:
	var image := concrete.duplicate() as Image
	for y in range(SIDE):
		for x in range(SIDE):
			var u := float(x) / (SIDE - 1)
			var v := float(y) / (SIDE - 1)
			var distances := [v, 1.0 - u, 1.0 - v, u]
			var paint := 0.0
			for side in range(4):
				var distance: float = distances[side]
				if not links & (1 << side):
					paint = maxf(paint, 1.0 - smoothstep(0.008, 0.024, absf(distance - 0.052)))
				elif markings & (1 << side):
					var along := u if side % 2 == 0 else v
					if along > 0.19 and along < 0.72:
						paint = maxf(paint, 1.0 - smoothstep(0.011, 0.031, distance))
			image.set_pixel(x, y, highway_pavement(concrete.get_pixel(x, y)).lerp(Color(0.84, 0.82, 0.71), paint * 0.85))
	return image

func prepare_bevels(concrete: Image) -> Error:
	var grass := load_ground("grass")
	if grass == null:
		return ERR_FILE_NOT_FOUND
	var square := "res://assets/terrain/concrete-bevel-top-down.png"
	var diamond := "res://assets/terrain/concrete-bevel-isometric.png"
	var size := Vector2i(SIDE, SIDE)
	var ground: Array[Image] = []
	for mask in range(16):
		var image := concrete.duplicate() as Image
		for y in range(SIDE):
			for x in range(SIDE):
				var u := float(x) / (SIDE - 1)
				var v := float(y) / (SIDE - 1)
				var corners := [u + v, 1.0 - u + v, 2.0 - u - v, 1.0 + u - v]
				var cut := 1.0
				for corner in range(4):
					if mask & (1 << corner): cut = minf(cut, corners[corner])
				image.set_pixel(x, y, grass.get_pixel(x, y).lerp(concrete.get_pixel(x, y), smoothstep(0.45, 0.51, cut)))
		ground.append(image)
		write_runtime_tile("concrete-bevel-%02d" % mask, square, tile_origin(mask, size))
	var error := write_atlas(square, ground, size, false)
	if error != OK:
		return error
	error = write_atlas(diamond, ground, Vector2i(SIDE, SIDE / 2), true)
	if error != OK:
		return error
	write_bevel_tileset("ConcreteBevelTopDown", square, size, false)
	write_bevel_tileset("ConcreteBevelIsometric", diamond, Vector2i(SIDE, SIDE / 2), true)
	return OK

func highway_tile(concrete: Image, links: int, marked: bool) -> Image:
	var image := concrete.duplicate() as Image
	var sides := [Vector2.UP, Vector2.RIGHT, Vector2.DOWN, Vector2.LEFT]
	var corner := links in [3, 6, 9, 12]
	var junction := links in [7, 11, 13, 14, 15]
	var center := Vector2(0.5 if links & 2 else -0.5, 0.5 if links & 4 else -0.5)
	for y in range(SIDE):
		for x in range(SIDE):
			var point := Vector2(x, y) / (SIDE - 1) - Vector2(0.5, 0.5)
			var distance := point.length()
			if corner:
				# The arc reaches both edges perpendicular to the joint, at the same width as a straight tile.
				distance = absf(point.distance_to(center) - 0.5)
			else:
				for direction in range(4):
					if (links & (1 << direction)) == 0:
						continue
					var axis: Vector2 = sides[direction]
					distance = minf(distance, point.distance_to(axis * clampf(point.dot(axis), 0.0, 0.5)))
			var base := concrete.get_pixel(x, y)
			var pavement := highway_pavement(base)
			var edge_line := 1.0 - smoothstep(0.013, 0.031, absf(distance - 0.36))
			pavement = pavement.lerp(Color(0.82, 0.81, 0.72), edge_line * 0.82)
			var dash := maxf(absf(point.x), absf(point.y))
			if links != 0 and dash > 0.30 and dash < 0.44:
				var center_line := 1.0 - smoothstep(0.009, 0.031, distance)
				pavement = pavement.lerp(Color(0.86, 0.74, 0.44), center_line * 0.94)
			if marked and corner:
				var lines := 1.0 - smoothstep(0.008, 0.023, absf(distance - 0.025))
				pavement = pavement.lerp(Color(0.91, 0.79, 0.46), lines * (1.0 - smoothstep(0.36, 0.47, dash)))
			elif marked and junction:
				for direction in range(4):
					if (links & (1 << direction)) == 0:
						continue
					var axis: Vector2 = sides[direction]
					var along := point.dot(axis)
					var across := point.cross(axis)
					# Stop bars mark the incoming lane and leave the middle open.
					if across > 0.07 and across < 0.30:
						var bar := 1.0 - smoothstep(0.012, 0.030, absf(along - 0.30))
						pavement = pavement.lerp(Color(0.88, 0.86, 0.77), bar * 0.9)
			image.set_pixel(x, y, base.lerp(pavement, 1.0 - smoothstep(0.393, 0.415, distance)))
	return image

func write_highway_tileset(file: String, texture: String, size: Vector2i, isometric: bool, marker := "highway"):
	var text := '[gd_resource type="TileSet" format=3]\n\n[ext_resource type="Texture2D" path="%s" id="1"]\n\n' % texture
	text += '[sub_resource type="TileSetAtlasSource" id="Atlas"]\ntexture = ExtResource("1")\n'
	text += "margins = Vector2i(2, 2)\nseparation = Vector2i(4, 4)\ntexture_region_size = Vector2i(%d, %d)\n" % [size.x, size.y]
	var sides := ["top_right_side", "bottom_right_side", "bottom_left_side", "top_left_side"] if isometric \
		else ["top_side", "right_side", "bottom_side", "left_side"]
	for links in range(16):
		var tile := "%d:0/0" % links
		text += '%s = 0\n%s/custom_data_0 = "%s"\n%s/terrain_set = 0\n%s/terrain = 0\n' % [tile, tile, marker, tile, tile]
		for direction in range(4):
			text += "%s/terrains_peering_bit/%s = %d\n" % [tile, sides[direction], 0 if links & (1 << direction) else -1]
	text += "\n[resource]\n"
	if isometric:
		text += "tile_shape = 1\ntile_layout = 5\n"
	text += "tile_size = Vector2i(%d, %d)\n" % [size.x, size.y]
	text += 'terrain_set_0/mode = 2\nterrain_set_0/terrain_0/name = "Highway"\nterrain_set_0/terrain_0/color = Color(0.45, 0.46, 0.47, 1)\n'
	text += 'custom_data_layer_0/name = "VisualId"\ncustom_data_layer_0/type = 4\nsources/0 = SubResource("Atlas")\n'
	save_text(ROOT + file + ".tres", text)

func write_bevel_tileset(file: String, texture: String, size: Vector2i, isometric: bool):
	var text := '[gd_resource type="TileSet" format=3]\n\n[ext_resource type="Texture2D" path="%s" id="1"]\n\n' % texture
	text += '[sub_resource type="TileSetAtlasSource" id="Atlas"]\ntexture = ExtResource("1")\n'
	text += "margins = Vector2i(2, 2)\nseparation = Vector2i(4, 4)\ntexture_region_size = Vector2i(%d, %d)\n" % [size.x, size.y]
	for mask in range(16):
		var tile := "%d:0/0" % mask
		text += '%s = 0\n%s/custom_data_0 = "concrete-bevel-%02d"\n%s/custom_data_1 = true\n' % [tile, tile, mask, tile]
	text += "\n[resource]\n"
	if isometric:
		text += "tile_shape = 1\ntile_layout = 5\n"
	text += "tile_size = Vector2i(%d, %d)\n" % [size.x, size.y]
	text += 'custom_data_layer_0/name = "VisualId"\ncustom_data_layer_0/type = 4\n'
	text += 'custom_data_layer_1/name = "DirectionalVisual"\ncustom_data_layer_1/type = 1\nsources/0 = SubResource("Atlas")\n'
	save_text(ROOT + file + ".tres", text)

func patch_field(bits: int, overlay_center: bool, u: float, v: float) -> float:
	var nw := corner_value(bits, 0)
	var ne := corner_value(bits, 1)
	var se := corner_value(bits, 2)
	var sw := corner_value(bits, 3)
	var center := 1.0 if overlay_center else -1.0
	var x := u - 0.5
	var y := v - 0.5
	# The four planes meet on the two diagonals. Keep the original field in a strip along each edge.
	var edge_distance := minf(minf(u, 1.0 - u), minf(v, 1.0 - v))
	var radius := 0.0 if angular else 0.18 * smoothstep(0.08, 0.22, edge_distance)
	return center + (ne + se - nw - sw) * x * 0.5 + (se + sw - nw - ne) * y * 0.5 \
		+ ((ne + sw) * 0.5 - center) * rounded_abs(x - y, radius) \
		+ ((nw + se) * 0.5 - center) * rounded_abs(x + y, radius)

func rounded_abs(value: float, radius: float) -> float:
	var distance := absf(value)
	return distance if distance >= radius else (value * value / radius + radius) * 0.5

func corner_value(bits: int, corner: int) -> float:
	return 1.0 if (bits & (1 << corner)) != 0 else -1.0

func diagonal_field(direction: int, u: float, v: float) -> float:
	match direction:
		0: return u + v - 1.0
		1: return 1.0 - u - v
		2: return u - v
		_: return v - u

func tile_origin(index: int, size: Vector2i) -> Vector2i:
	return Vector2i(index % COLUMNS, index / COLUMNS) * (size + Vector2i.ONE * (2 * GUTTER)) + Vector2i.ONE * GUTTER

func write_atlas(path: String, tiles: Array[Image], size: Vector2i, isometric: bool) -> Error:
	var stride := size + Vector2i.ONE * (2 * GUTTER)
	var rows := maxi(3, (tiles.size() + COLUMNS - 1) / COLUMNS)
	var atlas := Image.create_empty(stride.x * COLUMNS, stride.y * rows, false, Image.FORMAT_RGBA8)
	for i in range(tiles.size()):
		var tile := project_diamond(tiles[i], size) if isometric else tiles[i]
		var origin := tile_origin(i, size)
		for y in range(-GUTTER, size.y + GUTTER):
			for x in range(-GUTTER, size.x + GUTTER):
				atlas.set_pixelv(origin + Vector2i(x, y), tile.get_pixel(clampi(x, 0, size.x - 1), clampi(y, 0, size.y - 1)))
	return atlas.save_png(path)

func project_diamond(source: Image, size: Vector2i) -> Image:
	var tile := Image.create_empty(size.x, size.y, false, Image.FORMAT_RGBA8)
	for y in range(size.y):
		for x in range(size.x):
			var horizontal := (x + 0.5) / size.x - 0.5
			var vertical := (y + 0.5) / size.y
			var u := vertical + horizontal
			var v := vertical - horizontal
			if u >= 0.0 and u < 1.0 and v >= 0.0 and v < 1.0:
				tile.set_pixel(x, y, source.get_pixel(int(u * SIDE), int(v * SIDE)))
	return tile

func visual_id(index: int) -> String:
	if index == 0: return first
	if index == 31: return second
	if index >= 36: return EXTRA_GROUND[index - 36]
	return "%s-%02d" % [prefix, index]

func write_tileset(file: String, texture: String, size: Vector2i, isometric: bool, count: int):
	var text := '[gd_resource type="TileSet" format=3]\n\n[ext_resource type="Texture2D" path="%s" id="1"]\n\n' % texture
	text += '[sub_resource type="TileSetAtlasSource" id="Atlas"]\ntexture = ExtResource("1")\n'
	text += "margins = Vector2i(%d, %d)\nseparation = Vector2i(%d, %d)\ntexture_region_size = Vector2i(%d, %d)\n" % [
		GUTTER, GUTTER, 2 * GUTTER, 2 * GUTTER, size.x, size.y]
	var corners := DIAMOND_CORNERS if isometric else CORNERS
	for index in range(count):
		var tile := "%d:%d/0" % [index % COLUMNS, index / COLUMNS]
		var visual := visual_id(index)
		var ground := ("road" if visual == "concrete" else visual) if index >= 36 else terrain_id
		text += "%s = 0\n%s/custom_data_0 = \"%s\"\n%s/custom_data_1 = \"%s\"\n" % [
			tile, tile, ground, tile, visual]
		if index != 0 and index != 31 and index < 36:
			text += "%s/custom_data_2 = true\n" % tile
		if index < 32:
			text += "%s/terrain_set = 0\n%s/terrain = %d\n" % [tile, tile, index / 16]
			for corner in range(4):
				text += "%s/terrains_peering_bit/%s = %d\n" % [tile, corners[corner], (index >> corner) & 1]
	text += "\n[resource]\n"
	if isometric:
		text += "tile_shape = 1\ntile_layout = 5\n"
	text += "tile_size = Vector2i(%d, %d)\n" % [size.x, size.y]
	text += 'terrain_set_0/mode = 1\nterrain_set_0/terrain_0/name = "%s"\nterrain_set_0/terrain_0/color = %s\n' % [
		first.capitalize(), TERRAIN_SWATCHES.get(first, TERRAIN_SWATCHES["grass"])]
	text += 'terrain_set_0/terrain_1/name = "%s (visual)"\nterrain_set_0/terrain_1/color = %s\n' % [
		"Dirt" if second == "mud" else second.capitalize(), TERRAIN_SWATCHES.get(second, TERRAIN_SWATCHES["mud"])]
	text += 'custom_data_layer_0/name = "TerrainId"\ncustom_data_layer_0/type = 4\ncustom_data_layer_1/name = "VisualId"\ncustom_data_layer_1/type = 4\n'
	text += 'custom_data_layer_2/name = "DirectionalVisual"\ncustom_data_layer_2/type = 1\nsources/0 = SubResource("Atlas")\n'
	save_text(ROOT + file + ".tres", text)

func save_text(path: String, text: String):
	var file := FileAccess.open(path, FileAccess.WRITE)
	file.store_string(text)
