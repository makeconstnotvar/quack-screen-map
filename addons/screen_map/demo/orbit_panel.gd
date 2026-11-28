extends Control

const BACKGROUND := Color("#111e2a")
const INK := Color("#e9f6fa")
const SECONDARY := Color("#a9c2cf")
const ACCENT := Color("#71e6d3")
const ROUTES := {
	"launch": [["Begin flight", "flight"], ["Flight settings", "settings"]],
	"settings": [["Return to launch", "launch"]],
	"flight": [["Pause", "pause"], ["Complete flight", "results"]],
	"pause": [["Resume", "flight"], ["Return to launch", "launch"]],
	"results": [["Return to launch", "launch"]],
}

@export var state := "launch"
@export var heading := "Orbit Log"
@export_multiline var detail := "Run a short flight from the station."
@export var reading := "Station ready"


func _ready() -> void:
	var panel := VBoxContainer.new()
	panel.set_anchors_and_offsets_preset(Control.PRESET_BOTTOM_WIDE)
	panel.offset_left = 34
	panel.offset_right = -34
	panel.offset_top = -160
	panel.offset_bottom = -32
	panel.add_theme_constant_override("separation", 12)
	add_child(panel)
	for route: Array in ROUTES[state]:
		var button := Button.new()
		button.text = route[0]
		button.custom_minimum_size.y = 48
		button.add_theme_font_size_override("font_size", 17)
		button.pressed.connect(_open.bind(route[1]))
		panel.add_child(button)


func _open(path: String) -> void:
	get_tree().change_scene_to_file("res://addons/screen_map/demo/%s.tscn" % path)


func _draw() -> void:
	draw_rect(Rect2(Vector2.ZERO, size), BACKGROUND)
	var center := Vector2(size.x * 0.5, 234)
	for radius: int in [68, 96, 124]:
		draw_arc(center, radius, 0, TAU, 80, Color("#335a69"), 1, true)
	draw_circle(center, 45, Color("#294957"), true, -1, true)
	draw_arc(center, 45, -PI * 0.92, -PI * 0.22, 40, ACCENT, 2.5, true)
	var track_angle := float(ROUTES.keys().find(state)) * 0.65 - 2.45
	draw_circle(center + Vector2.from_angle(track_angle) * 96, 6, ACCENT, true, -1, true)
	draw_line(Vector2(34, 401), Vector2(size.x - 34, 401), Color("#335a69"), 1, true)
	var font := ThemeDB.fallback_font
	draw_string(font, Vector2(34, 60), "ORBIT LOG", HORIZONTAL_ALIGNMENT_LEFT, -1, 18, SECONDARY)
	draw_string(font, Vector2(34, 465), heading, HORIZONTAL_ALIGNMENT_LEFT, -1, 37, INK)
	draw_multiline_string(font, Vector2(34, 502), detail, HORIZONTAL_ALIGNMENT_LEFT, size.x - 68, 18, -1, SECONDARY)
	draw_string(font, Vector2(34, 614), reading, HORIZONTAL_ALIGNMENT_LEFT, -1, 16, ACCENT)
