# Fetches Nexus's AI CW decoder model (DeepCW) into EngineHost\deepcw\, as Nexus's own
# release build stages it (.github/workflows/release.yml, "Stage the DeepCW model"): the same
# release, the same two files, the same checksums. The model is AGPL-3.0-only, (c) e04
# (https://github.com/e04/deepcw-engine); it is not kept in this repo (15 MB binary), only its
# license and README are. Jimmy.csproj copies the folder next to jimmy-engine-host.exe when the
# files are there; without them CW decodes with the classic decoder only.
$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot '..\EngineHost\deepcw'
$want = @{
    'model.onnx'      = 'a7b3b4aa2610d3e88b8c7d4420eceee31be2d0ae595b3413264334f3ffb1eab5'
    'model.onnx.json' = 'b4342157b90229ee7380e165f3d8036179b80d1e6ae02f2557388b7fcd558c01'
}
$ok = $true
foreach ($f in $want.Keys) {
    $p = Join-Path $dir $f
    if (-not (Test-Path $p) -or (Get-FileHash $p -Algorithm SHA256).Hash.ToLower() -ne $want[$f]) { $ok = $false }
}
if ($ok) { 'DeepCW model: already in place'; exit 0 }
& gh release download deepcw-model-v1 --repo kd9taw/Nexus --pattern 'model.onnx*' --dir $dir --clobber
foreach ($f in $want.Keys) {
    $h = (Get-FileHash (Join-Path $dir $f) -Algorithm SHA256).Hash.ToLower()
    if ($h -ne $want[$f]) { throw "DeepCW $f checksum mismatch: $h" }
}
'DeepCW model: fetched and verified'
