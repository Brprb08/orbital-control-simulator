# Saving a sandbox

Press Escape for the simulation menu. Ctrl+S saves, Ctrl+Shift+S saves under a new name and Ctrl+O opens the library. The Editor starts with the scene as authored. Builds start at the main menu. Settings can change each independently to the menu, default simulation or latest save.

Choose Open saves folder in Settings. Under Unity's Application.persistentDataPath, Saves holds manual files, Import-Export holds editable JSON, and Autosaves and EditorAutosaves are separate. On Windows the default root is %USERPROFILE%\AppData\LocalLow\BrendanPelto\Orbital Control Simulator.

Builds default to three rotating slots every five real minutes. Editor autosaves start off. Autosaves wait during placement, active thrust, draft editing and plan review. A manual overwrite keeps at most one .bak alongside that file. A failed check on the original protects an existing backup from replacement. Deleting a scenario also removes its backup.

Use the in-game menu to stop Play Mode if you want the save prompt. Stopping directly from the Unity toolbar can skip it. Save manually for a specific orbital instant. Time passing alone does not trigger the unsaved edits prompt.

## Editing

An .orbit file is gzip-compressed UTF-8 JSON. Export JSON or use Python to create an independent copy in Import-Export. In this example run Python from the saves folder.

```python
import gzip, json
from pathlib import Path

with gzip.open("Atlas.orbit", "rt", encoding="utf-8") as source:
    data = json.load(source)
assert data["saveVersion"] in (1, 2)
for craft in data["satellites"]:
    print(craft["name"], craft["positionM"], craft["velocityMps"])
with Path("../Import-Export/Atlas-copy.json").open("x", encoding="utf-8") as out:
    json.dump(data, out, indent=2, allow_nan=False)
```

Positions and velocities are relative to Earth in simulator inertial XYZ order, in metres and metres per second. Keep IDs stable across references. Constellation design and actual member states are separate. Changing the design alone will not reposition satellites. Use Edit orbit for that.

The sandbox snapshot includes physical state and communications. Mission records are separate. Version 2 includes scheduled manual burns and ongoing rendezvous plans, including the final coast. Version 1 loads without a schedule. Finish active thrust before saving. Drafts and unaccepted proposals are excluded. Some invalid records can be skipped after review. Unreadable files, invalid global state and unsupported versions can prevent loading entirely.

## Compatibility tests

In Unity Test Runner, run EditMode tests filtered to ScenarioStoreTests. Tests/BaselineV1.json is a frozen example of shipped data. Keep it unchanged even if names, units or defaults change.

1. For each new format, keep a fixture from the last working version before changing the writer.
2. Read the old version using its original fields and convert to the new model before current validation. Reject unknown future versions.
3. For every old fixture, check expected physical values, IDs, membership and station references after upgrading. Save to a temporary file and reload it to check the current writer as well.
4. Run the recovery and backup tests. In Play Mode compare a paused scenario before and after loading, including satellite positions, Earth rotation and active station links.

