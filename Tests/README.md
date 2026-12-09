# Tests

These check the one thing that must never go wrong: that every schematic pin connects to the
footprint pad EasyEDA says it should.

## PinTests

Unit tests of the pin matching (`PinAssigner`, `PinAssignment`, `SymbolParts`) with real EasyEDA
pin data and deliberately unsafe cases (lines starting `SAFETY` must end in `FALLBACK` or
`REFUSED`).

    dotnet run --project Tests/PinTests

## LibraryCheck

An independent check of a finished library. It reads the saved `.SchLib` and `.PcbLib` files
directly (not through Altium or the plugin), works out which pad each pin really connects to
(pin designators plus the footprint model's pin map) and compares that with EasyEDA's own data
for each part.

    pip install olefile
    python3 Tests/LibraryCheck/verify.py EasyEDAPlus.SchLib EasyEDAPlus.PcbLib \
        Tests/LibraryCheck/ee_part1.json Tests/LibraryCheck/ee_compact.json

`ee_*.json` hold EasyEDA's pin numbers, pin names and footprint pads for the test parts.
