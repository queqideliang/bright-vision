# Using BRIGHT VISION

1. Extract all files from the browser Viewer ZIP and open its local server as described in the archive. Alternatively, use the hosted workbench. Open an IFC or BV ZIP on your device. Select an element to see its properties. Use the measurement and section controls in the viewport.
2. Open **Quantities**. For IFC, select a quantity set and field. Check units, source, valid coverage and missing entries. Use the component, category or storey breakdown and export the scoped table to CSV. BV ZIP quantities depend on what the Revit author exported. A recorded zero is valid; an absent quantity has no numeric value.
3. Open **Version comparison**, select the old and new IFC files and confirm their project and source. Filter changes, inspect both values and locate an element on the appropriate revision. Compare valid totals on each revision separately from the delta for common elements valued on both sides. Export the differences as CSV.
4. Review changed or ambiguous GlobalIds before confirming an asset match. The comparison covers available properties and source quantities. Review geometry separately. In the hosted candidate, export the revision binding list and import it in **Operations** within the same project to review links to existing work orders and evidence.
5. The hosted Operations geometry preview accepts GLB, glTF with its referenced files, OBJ with MTL and textures, and STL. Select companion files together and confirm source units. Mesh formats supply geometry; BIM quantity fields must come from a semantic model. In-page telemetry and patrol demonstrations are marked as simulations.

## Trace a quantity export

Build the Viewer from the current main branch and open a local file. Compare the CSV revision digest with the SHA-256 of the original IFC or BV ZIP. Check the source file, scope and UTC export time. If a digest is unavailable, reopen the original file and export again.

IFC exports include IfcProject.GlobalId. Within grouped rows, read the component IDs, IFC GlobalIds and statuses in the same line order. Import ID columns as text to preserve leading zeros. A `unique` ID occurs once in this revision. Review `duplicate`, `invalid`, `missing` and `not-provided` entries against the source before linking records. BV ZIP exports retain the Revit source references.

## Learning and demos

Follow the ESP32 course in the [AI Learning Center](https://bim-ai.netlify.app/learn/index.html) or open the [customer demo](https://bim-ai.netlify.app/learn/showcase.html). Both are in Chinese. Course progress and forum posts stay in the current browser. A shared page link excludes local posts.

### ESP32-S3 interactive labs

Open the hosted [ESP32-S3 labs in Chinese](https://bim-ai.netlify.app/learn/esp-labs/index.html#/lessons?lang=zh) to run simulations and read example code, or choose a course below. In course 05, adjust the LED brightness and return to the original course to ask a question. The editor includes the lab link. Add your observations and save the draft as a post. Posts stay in this browser without cloud sync.

The main BRIGHT course uses a classic ESP32. The simulator uses an ESP32-S3. Verify the pinout and firmware for your own board before applying an example. The simulator has no physical serial connection and cannot flash a device.

| BRIGHT course | S3 lab or reference |
| --- | --- |
| 00 | [Compare development tools and board detection](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=00#/lessons/00?lang=zh) |
| 01 | [Identify the data cable and the two USB interfaces on the S3](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=01#/lessons/00?lang=zh) |
| 02 | [Read the simulated serial log and compare heartbeat intervals](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=02#/lessons/01?lang=zh) |
| 04 | [Locate GPIO numbers on the S3 pinout](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=04#/datasheet/pins?lang=zh) |
| 05 | [Adjust LED brightness and trace breadboard connections](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=05#/lessons/02?lang=zh) |
| 06 | [Inspect I²C addresses and acknowledgement bits](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=06#/datasheet/blocks/i2c?lang=zh) |
| 07 | [Compare display updates on SPI and I²C OLED screens](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=07#/lessons/03?lang=zh) |
| 09 | [Distinguish Wi-Fi discovery from joining a network](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=09#/lessons/W1?lang=zh) |

The hosted labs build on [esp-labs-web](https://github.com/agharsallah/esp-labs-web) and [esp-labs](https://github.com/agharsallah/esp-labs), both distributed under the MIT License. Copyright (c) 2026 Abderrehmen Gharsallah.

[Start the workbench](https://bim-ai.netlify.app/workbench) · [Downloads and checksums](https://github.com/queqideliang/bright-vision/releases) · [Revit guide](tools/bright-revit-exporter/USER_GUIDE.md)
