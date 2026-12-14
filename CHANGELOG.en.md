# Changelog

## Revit add-in 1.17.0 preview

[Standalone installer and checksums](https://github.com/queqideliang/bright-vision/releases/tag/revit-v1.17.0) · [Offline BV ZIP to SCV utility](https://github.com/queqideliang/bright-vision/releases/download/revit-v1.17.0/BV-SCV-Offline-1.17.0.zip)

- Choose BV ZIP, both files, or SCV only. SCV only uses a temporary ZIP and preserves existing sibling files. Select both formats to retain the ZIP for retries.
- If ZIP succeeded, extract the portable tool into a local folder and run `Bright.Vision.Scv.exe`. Choose the existing BV ZIP and a new SCV path. The Windows x64 tool includes its own runtime.
- Balanced retains visible properties. Detailed retains the original Revit mesh and reads full engineering properties. Preview reduces curved surface detail and omits textures. Advanced settings include compression, memory and output budgets, and optional uncompressed staging for SCV only.
- SCV carries geometry and detailed properties. Check `param_details` for names shared across scopes. Retain a BV ZIP with the relevant options for quantity snapshots, engineering trees and drawings. The converter adapts its memory budget to available RAM up to 16 GiB. Each uncompressed entry and the entire SCV must fit below 4 GiB. Split larger models by view. Validate external ingestion separately.


## Web 2026.12.11 candidate · Changes since 2026.12.07

- The local assistant now lists components whose only storey entry is the Revit exporter's unassigned group in its missing-data check. Storey browsing retains the source groups.

- Select an IFC source quantity by set, field and dimension. Review units, provenance, coverage and missing entries; export element, category or storey tables to CSV.
- Compare two IFC revisions locally. Filter additions, removals, changes and identity reviews, locate elements in either revision and export differences or revision bindings. Totals for valid values and deltas for common elements with values on both sides are shown separately.
- The hosted Operations candidate adds local geometry preview with companion files, asset binding and review of existing project work orders and photos. See the user guide for the scope of the standalone ZIP.
- Corrected the standalone Revit download to the published 1.16.0 preview. Published Desktop 0.10.1 bundles Revit 1.15.7. The add-in version is unchanged. Geometric change detection and field gateway validation are outside this release.

## Web 2026.12.07

Published the online workbench and standalone Web Viewer. [Previous release](https://github.com/queqideliang/bright-vision/releases/tag/web-2026.12.07) · [中文](CHANGELOG.md)
