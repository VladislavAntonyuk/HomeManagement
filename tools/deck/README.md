# Conference deck generator

Rebuilds `.NET Conf 2026 - Ukraine.pptx` in the repository root.
The generated slides (topics 01-04, the maps, the section and question slides) are drawn by `build.py`.
The speaker notes for them are in `notes.py`, keyed by slide title.

## Run

```powershell
python tools/deck/build.py ".NET Conf 2026 - Ukraine.pptx" "$env:TEMP\deck.pptx" tools/deck
```

Check the output, then copy it over the deck in the repository root.
`export.ps1` renders chosen slides to PNG through PowerPoint, for a visual check:

```powershell
.\tools\deck\export.ps1 -Deck "$env:TEMP\deck.pptx" -OutDir "$env:TEMP\deck-png" -Slides 4,11,24
```

## What is kept from the input deck

- Slides after the maps of topics 05, 06 and 07 (`HAND_MADE_AFTER`) are kept as they are, with their notes.
- Slides listed in `KEEP_AS_IS` replace their generated version.
- Photos and videos the generator places are taken from the input deck by shape name, such as `hub-screenshot` or `aspire-run`.
  To swap one, use Change Picture in PowerPoint, so the shape keeps its name.
- `media/` is only a fallback for a media key the deck does not have yet; it is not committed.

## Speaker photos

Put a square photo at `speakers/<Full Name>.jpg` (or `.png`), for example `speakers/Vladislav Antonyuk.jpg`.
The topic slides then show it as a round photo next to the speaker's name.

## Requirements

Python 3 with `python-pptx`, `lxml` and `Pillow`.
`export.ps1` needs PowerPoint on Windows.
