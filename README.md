# Quack Screen Map

Map the screens and states of a Godot interface on a single editor canvas. Attach screenshots to scenes, group related states, draw navigation routes, and preview the transition between two states.

![Screen Map with the five-state Orbit Log demo](docs/screen-map.png)

## Install

Use **Godot 4.5.2 .NET or newer** and the .NET SDK required by your editor version. Copy the `addons/screen_map` directory from the release ZIP into your project's `addons/` directory. Build the C# project, enable **Quack Screen Map** in **Project → Project Settings → Plugins**, and open the **Screen Map** tab.

The initial beta was tested on macOS with Godot 4.5.2 .NET and 4.7.2 .NET.

To run the included demo from a checkout, open this repository's `project.godot` in Godot .NET, build its C# project, and choose **Screen Map → Load Demo**.

## Map a project

1. Choose **Add Screen** and select a project scene. Add the same scene again to document another state.
2. Select the new card to edit its title, group and section and assign a screenshot. Double-click the card to open its source scene.
3. Add transitions in the selected card's details. Give each a destination, action label, optional condition, and preview effect.
4. Choose **Save Map** and commit `screen_map.json` along with any screenshots you want to share with the team. Each editor keeps its canvas arrangement and arrow visibility locally.

The canvas offers several layouts, a group picker, and a filter for connections touching the selected group. Drag the group header to move it. Scroll to pan vertically or hold Shift to pan horizontally. Hold Ctrl or Command while scrolling to zoom. Middle-button drag and Space-drag pan the canvas. On macOS, select a card with a screenshot and press **⌘C** or choose **Copy PNG** to copy the image at its original resolution.

The map stores authored states and routes. The preview plays the selected effect between the attached screenshots in the editor.

## Credits

Quack Screen Map grew out of the screen overview built for Quack games. The original overview was integrated with [Godot Scene Manager](https://github.com/esdg/GodotSceneManager) by esdg. See [LICENSE](LICENSE) for the MIT license and copyright notices.

AI-assisted tools were used to adapt and review the C# and GDScript source and to prepare the documentation. The demo screenshots were rendered from the included Godot scenes.
