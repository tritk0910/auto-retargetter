# Tests

```bash
dotnet test
```

Most tests need Sekiro files in `tests/TestData/`. The folder is git-ignored because the files belong to
FromSoftware. When the folder is missing, those tests are **skipped** and the synthetic tests still run.
Tests marked `[GameFact]` also need the game installed at
`C:\Program Files (x86)\Steam\steamapps\common\Sekiro`.

## Setting up `tests/TestData`

Unpack the anibnds with [WitchyBND](https://github.com/ividyon/WitchyBND) or a similar tool, then copy
the files into this layout:

```
tests/TestData/
├── geni/                      from chr/c7110.anibnd.dcx (Genichiro)
│   ├── skeleton.hkx
│   ├── c7110.compendium
│   └── a000_003026.hkx
└── isshin/                    from chr/c5400.anibnd.dcx (Isshin)
    ├── skeleton.hkx
    ├── c5400.compendium
    ├── base_a000_003000.hkx   a000_003000.hkx, renamed
    └── a000_003090.hkx        a manual 3ds Max retarget of c7110 a000_003026 (reference result)
```

You can't get `a000_003090.hkx` from the game. Without it, put any c5400 animation there: the tests
that compare against the manual retarget will fail, and the rest will run.

The data-dependent tests use `[DataFact]` / `[DataTheory]`, and `[GameFact(NeedsTestData = true)]` when
they need both (see `TestUtil.cs`).
