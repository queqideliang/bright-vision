# Using BRIGHT VISION

## Revit add-in 1.17.0 preview

[Standalone installer and checksums](https://github.com/queqideliang/bright-vision/releases/tag/revit-v1.17.0) · [Offline BV ZIP to SCV utility](https://github.com/queqideliang/bright-vision/releases/download/revit-v1.17.0/BV-SCV-Offline-1.17.0.zip)

- Choose BV ZIP, both files, or SCV only. SCV only uses a temporary ZIP and preserves existing sibling files. Select both formats to retain the ZIP for retries.
- If ZIP succeeded, extract the portable tool into a local folder and run `Bright.Vision.Scv.exe`. Choose the existing BV ZIP and a new SCV path. The Windows x64 tool includes its own runtime.
- Balanced retains visible properties. Detailed retains the original Revit mesh and reads full engineering properties. Preview reduces curved surface detail and omits textures. Advanced settings include compression, memory and output budgets, and optional uncompressed staging for SCV only.
- SCV carries geometry and detailed properties. Check `param_details` for names shared across scopes. Retain a BV ZIP with the relevant options for quantity snapshots, engineering trees and drawings. The converter adapts its memory budget to available RAM up to 16 GiB. Each uncompressed entry and the entire SCV must fit below 4 GiB. Split larger models by view. Validate external ingestion separately.


1. Extract all files from the browser Viewer ZIP and open its local server as described in the archive. Alternatively, use the hosted workbench. Open an IFC or BV ZIP on your device. Select an element to see its properties. Use the measurement and section controls in the viewport.
2. Open **Quantities**. For IFC, select a quantity set and field. Check units, source, valid coverage and missing entries. Use the component, category or storey breakdown and export the scoped table to CSV. BV ZIP quantities depend on what the Revit author exported. A recorded zero is valid; an absent quantity has no numeric value.
3. Open **Version comparison**, select the old and new IFC files and confirm their project and source. Filter changes, inspect both values and locate an element on the appropriate revision. Compare valid totals on each revision separately from the delta for common elements valued on both sides. Export the differences as CSV.
4. Review changed or ambiguous GlobalIds before confirming an asset match. The comparison covers available properties and source quantities. Review geometry separately. In the hosted candidate, export the revision binding list and import it in **Operations** within the same project to review links to existing work orders and evidence.
5. The hosted Operations geometry preview accepts GLB, glTF with its referenced files, OBJ with MTL and textures, and STL. Select companion files together and confirm source units. Mesh formats supply geometry; BIM quantity fields must come from a semantic model. In-page telemetry and patrol demonstrations are marked as simulations.

## Find a component by its source Revit ID

See the [48-door review walkthrough](https://bim-ai.netlify.app/?lang=en#engineering). These steps apply to the [current web workbench](https://bim-ai.netlify.app/workbench) and a Viewer built from the latest source. The published desktop installer has not been updated.

1. Open a BV ZIP that includes source identifiers. Get the complete ElementId from Revit or a review record for the same model revision.
2. In **Model hierarchy**, type `Revit #` followed by the full number. You can also enter `#` followed by the number or just the digits. Digits can also match ordinary text, so check the `Revit #` label in the results.
3. One source can have several placements. Filter by level and category, select the component and check its properties. If there are no results, clear the filters and check the revision and exported source information. IFC GlobalIds and Revit ElementIds are separate identifiers.

## Trace a quantity export

Build the Viewer from the current main branch and open a local file. Compare the CSV revision digest with the SHA-256 of the original IFC or BV ZIP. Check the source file, scope and UTC export time. If a digest is unavailable, reopen the original file and export again.

IFC exports include IfcProject.GlobalId. Within grouped rows, read the component IDs, IFC GlobalIds and statuses in the same line order. Import ID columns as text to preserve leading zeros. A `unique` ID occurs once in this revision. Review `duplicate`, `invalid`, `missing` and `not-provided` entries against the source before linking records. BV ZIP exports retain the Revit source references.

## BRIGHT Academy

[BRIGHT Academy](https://bim-ai.netlify.app/academy) offers 21 lessons in Chinese across four tracks. Start with [Find an IFC element by equipment tag](https://bim-ai.netlify.app/academy?lesson=bim-01) to match fan tags to IFC line numbers and GlobalIds.

| Track | Lessons | Practice |
| --- | ---: | --- |
| BIM delivery | 4 | Find elements, export quantities and trace corrective work orders to supporting records |
| Smart hardware | 11 | Follow the [original ESP32 lessons](https://bim-ai.netlify.app/learn/index.html) with ESP Labs simulations |
| IoT | 3 | Map sensors, identify missing readings and prepare an inspection handover |
| AI in engineering | 3 | Check AI answers, review criteria and evidence for engineering decisions |

### Progress and discussions

1. Guest progress stays in the current browser. Sign in to Academy with your BRIGHT workbench account to sync progress across devices.
2. Open [Learning records](https://bim-ai.netlify.app/academy?view=records) in the browser where you completed the lessons. Check your account before importing local completions. The import starts only when you request it.
3. Sign in and open [Course discussions](https://bim-ai.netlify.app/academy?discuss=all) to start or reply to a topic. Other learners can see your alias and your posts. Use sample data and keep customer and personal details private.

Posts in the original hardware forum always stay in the current browser. Signing in and importing completions never upload those posts. Use the [customer demo](https://bim-ai.netlify.app/learn/showcase.html) to introduce the lessons.

### ESP32-S3 interactive labs

Open the hosted [ESP32-S3 labs in Chinese](https://bim-ai.netlify.app/learn/esp-labs/index.html#/lessons?lang=zh) to run simulations and read example code. Eight hardware lessons have a related experiment or reference below. In course 05, adjust the LED brightness and return to the original course to ask a question. The editor includes the lab link. Add your observations and save the post locally. To involve other learners, start a separate topic in Academy.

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
