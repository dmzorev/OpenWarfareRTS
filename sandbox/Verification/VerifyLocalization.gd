extends SceneTree

func _initialize():
    run.call_deferred()

func find(id):
    return current_scene.find_child(id, true, false)

func choose(id, index):
    var field = find(id)
    field.select(index)
    field.item_selected.emit(index)

func run():
    var path = "user://verify-localization-%s.cfg" % OS.get_process_id()
    ProjectSettings.set_setting("openwarfare/settings_path", path)
    var config := ConfigFile.new()
    var expected = "ru" if OS.get_locale_language() == "ru" else "en"
    assert(not FileAccess.file_exists(path))
    change_scene_to_file("res://Main.tscn")
    await scene_changed
    assert(find("MainSettings").text == ("Настройки" if expected == "ru" else "Settings"))
    assert(config.load(path) == OK)
    assert(config.get_value("localization", "language") == expected)
    assert(config.get_value("localization", "voice") == expected)
    print("PASS first launch ", OS.get_locale(), " -> ", expected)
    # Choose the opposite language and verify that the next launch keeps it.
    find("MainSettings").pressed.emit()
    choose("TextLanguage", 1 if expected == "ru" else 0)
    await process_frame
    await process_frame
    reload_current_scene()
    await scene_changed
    assert(find("MainSettings").text == ("Settings" if expected == "ru" else "Настройки"))
    find("MainSettings").pressed.emit()
    choose("TextLanguage", 0)
    await process_frame
    await process_frame
    assert(find("MainSettings").text == "Настройки")
    find("SettingsAlerts").pressed.emit()
    assert(find("VoiceLanguage").is_visible_in_tree() and not find("TextLanguage").is_visible_in_tree())
    choose("VoiceLanguage", 2)
    find("SettingsGeneral").pressed.emit()
    assert(find("MainSettings").text == "Настройки")
    choose("TextLanguage", 1)
    await process_frame
    await process_frame
    assert(find("MainSettings").text == "Settings" and find("TextLanguage").is_visible_in_tree())
    assert(find("SettingsAlerts").text == "Alerts")
    find("SettingsAlerts").pressed.emit()
    assert(find("VoiceLanguage").selected == 2)
    choose("VoiceLanguage", 1)
    config.clear()
    assert(config.load(path) == OK)
    assert(config.get_value("localization", "voice") == "ru")
    assert(config.get_value("localization", "language") == "en")
    find("MainSkirmish").pressed.emit()
    assert(find("Faction1").get_item_text(0) == "Standard")
    assert(find("Maps").get_item_text(0) == "Valley")
    assert(find("Launch").text == "Start match")
    DirAccess.remove_absolute(path)
    print("PASS OpenWarfare localization")
    quit()
