# photo-mover

Sorts photos and videos into dated folders, using the date each one was taken.

```
photo-mover --source D:\Camera --dest D:\Pictures

D:\Pictures\2023\2023_05\2023_05_06\IMG_0412.jpg
D:\Pictures\2023\2023_05\2023_05_07\IMG_0413.jpg
```

It is built to be safe to point at the only copy of your photos:

- **Nothing is overwritten** unless you ask. Two different photos with the same name are both kept.
- **`--dry-run`** shows exactly what would happen without touching a file.
- **`photo-mover undo`** puts everything from the last run back where it was.
- One unreadable file never stops the run; it is reported at the end and left where it is.

## Install

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet pack src/PhotoMover -c Release -o nupkg
dotnet tool install --global --add-source nupkg photo-mover
```

Or run it straight from a clone with `dotnet run --project src/PhotoMover -- <options>`.

## Usage

```
photo-mover --source <folder> --dest <folder> [options]
photo-mover undo [journal] [--dry-run]
```

`photo-mover --help` lists every option. The ones worth knowing about:

| Option | What it does |
| --- | --- |
| `--dry-run`, `-n` | Report what would happen and change nothing. Start here. |
| `--copy`, `-c` | Copy instead of move. |
| `--pattern`, `-p` | Choose the folder layout (see below). |
| `--on-conflict` | What to do when a *different* file already has the name: `rename` (default), `skip` or `overwrite`. |
| `--prune-duplicates` | When moving, delete source files that are already at the destination. |
| `--use-file-date` | File undated items by their file timestamp instead of leaving them behind. |
| `--recursive false` | Only look at the top level of the source folder. |
| `--verbose`, `-v` | List every file rather than a sample. |

The source and destination may be the same folder, which reorganises a library in place. The
destination may also sit inside the source; what has already been sorted is then left alone.

### Folder layout

`--pattern` is a path relative to the destination. Anything in braces is filled in per file:

| Token | Becomes |
| --- | --- |
| `{yyyy}` `{MM}` `{dd}` `{MMMM}` … | The capture date, using [.NET date format](https://learn.microsoft.com/dotnet/standard/base-types/custom-date-and-time-format-strings) letters (`y`, `M`, `d`, `H`). Month and day names are in English. |
| `{kind}` | `Photos` or `Videos` |
| `{camera}` | Make and model, or `Unknown camera` |

```
--pattern "{yyyy}/{yyyy}_{MM}/{yyyy}_{MM}_{dd}"     2023/2023_05/2023_05_06     (the default)
--pattern "{yyyy}/{MM} {MMMM}"                      2023/05 May
--pattern "{kind}/{yyyy}-{MM}"                      Videos/2023-05
--pattern "{camera}/{yyyy}"                         Canon EOS 5D/2023
```

## How the date is found

The first of these that yields a believable date wins:

1. EXIF *date taken*, then *date digitised*
2. The creation date Apple devices store in videos, which includes the local time
3. XMP metadata
4. The video header's creation time, converted from UTC to this computer's time zone
5. EXIF *date modified*, which editing software rewrites and so comes last
6. A timestamp in the file name, such as `IMG_20230506_123456.jpg`, `2023-05-06 12.34.56.jpg`
   or `IMG-20230506-WA0001.jpg`
7. With `--use-file-date` only: the earlier of the file's created and modified times

Dates in the future, or before 1905 (what a camera with no clock set tends to write), are treated
as missing. A file with no usable date stays where it is and is listed in the summary.

## Name clashes and duplicates

When the destination already has a file with the same name, the two are compared byte for byte.

- **Identical** files are duplicates. Nothing is copied. The source copy stays put unless
  `--prune-duplicates` is given, in which case it is deleted after the comparison is repeated
  at the moment of deletion.
- **Different** files are a name clash, handled by `--on-conflict`. The default keeps both by
  filing the newcomer as `name (2).jpg`.

This holds within a run too: two cards that both contain `IMG_0001.jpg` are sorted without either
being lost, and importing the same card twice changes nothing the second time.

Sidecar files (`.aae`, `.xmp`, `.thm`) follow the photo they are named after, and are renamed
with it.

## Undo

Each run that changes something writes a journal under the local application data folder
(`%LOCALAPPDATA%\photo-mover\journals` on Windows). `photo-mover undo` reverses the most recent
one; pass a journal path to reverse an older run, and `--dry-run` to preview.

Undo is conservative. It never overwrites a file and never deletes the last copy of one, so
anything you have edited, moved or replaced since the run is skipped and listed. The one thing it
cannot restore is a file replaced under `--on-conflict overwrite`.

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Finished, including "nothing to do" |
| 1 | Finished, but some files could not be moved |
| 2 | Bad arguments |
| 130 | Cancelled with Ctrl+C (the file in progress is completed first) |

## Development

```
dotnet test
```

The tests build real JPEG and QuickTime files in memory, so no sample media lives in the
repository.

## Upgrading from 1.x

Existing commands keep working: `--source`, `--dest`, `--copy`, `--overwrite` and
`--includeSubfolders` are all still accepted. Two defaults changed:

- A file with the same name at the destination is **no longer overwritten** by default. Pass
  `--overwrite` to get the old behaviour.
- EXIF *date taken* is now preferred over *date modified*, so edited photos are filed by when
  they were shot rather than when they were last saved.
