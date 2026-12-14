# BRIGHT VISION

[中文](README.md) · [User guide](PRODUCT_GUIDE.en.md) · [Changelog](CHANGELOG.en.md)

Open a local IFC or a Revit-exported BV ZIP to inspect geometry, select elements, read properties, measure and section the model. The community tools run on your device. The hosted workbench also provides optional account-based project services and Copilot.

[See the 48-door review walkthrough](https://bim-ai.netlify.app/?lang=en#engineering). Search a BV ZIP by source Revit element ID in the current web workbench or a Viewer built from the latest source. The published desktop installer has not been updated.

[BRIGHT Academy](https://bim-ai.netlify.app/academy) offers 21 lessons in Chinese across four tracks covering BIM delivery, smart hardware, IoT and AI in engineering. [Find an IFC element by equipment tag](https://bim-ai.netlify.app/academy?lesson=bim-01) · [Course discussions](https://bim-ai.netlify.app/academy?discuss=all) · [Learning records](https://bim-ai.netlify.app/academy?view=records)

Guest progress stays in this browser. Sign in with your BRIGHT account to sync progress, import local completions by choice and join discussions under an alias. Other learners can see these discussions. Posts in the [original ESP32 course and local forum](https://bim-ai.netlify.app/learn/index.html) stay on your device. [Customer demo](https://bim-ai.netlify.app/learn/showcase.html)

Try the hosted [ESP32-S3 interactive labs in Chinese](https://bim-ai.netlify.app/learn/esp-labs/index.html#/lessons?lang=zh). In the [course 05 LED lab](https://bim-ai.netlify.app/learn/esp-labs/index.html?course=05#/lessons/02?lang=zh), simulate dimming, read the code and return to the course with a link to the lab in your question. The labs build on [esp-labs-web](https://github.com/agharsallah/esp-labs-web) and [esp-labs](https://github.com/agharsallah/esp-labs) by Abderrehmen Gharsallah (MIT).

Build the Viewer from the current main branch to export quantity CSV files with a **SHA-256 digest** of the local IFC or BV ZIP. IFC exports also identify GlobalIds that occur more than once anywhere in the model. Check individual release notes for features in older downloads.

| Download | Version and scope |
| --- | --- |
| [Standalone browser Viewer](https://github.com/queqideliang/bright-vision/releases) | Extract the entire Web Viewer ZIP and follow the included startup instructions. |
| [Revit add-in installer](https://github.com/queqideliang/bright-vision/releases/tag/revit-v1.16.0) | Independent 1.16.0 preview with native civil and MEP quantity reports. |
| [Windows Desktop installer](https://github.com/queqideliang/bright-vision/releases/tag/viewer-v0.10.1) | Published 0.10.1 preview includes the frozen Revit 1.15.7 component. |

Check the SHA-256 file on the corresponding release page. In Revit, export a BV ZIP through the BV ribbon. In the Viewer, open the ZIP or IFC, inspect source quantities, or select two IFC revisions and inspect their changes. You can also [open your own model](https://bim-ai.netlify.app/workbench) or [try the kindergarten demo](https://bim-ai.netlify.app/workbench?demo=kindergarten).

Community source is licensed under [Apache-2.0](LICENSE). See the [third-party notices](THIRD-PARTY-NOTICES.md) and [community and services policy](COMMUNITY-AND-SERVICES.md). Hosted account services and proprietary dependencies are distributed separately.
