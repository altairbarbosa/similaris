$ErrorActionPreference = 'Stop'
$modelFolder = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Similaris\ImageAI'
New-Item -ItemType Directory -Path $modelFolder -Force | Out-Null

$models = @(
    @{
        Name = 'dinov2-small-int8.onnx'
        Uri = 'https://huggingface.co/Xenova/dinov2-small/resolve/c2bb04a51fab207c420665f1946016107bffc701/onnx/model_quantized.onnx?download=true'
        Hash = '3afdc8bc63b50558d6e5770f5b799bb82455c2311183a2de43803f343a29d917'
    },
    @{
        Name = 'lama-fp32.onnx'
        Uri = 'https://huggingface.co/Carve/LaMa-ONNX/resolve/c3c0c9e468934d62e79c329e35d82dd09ff8c444/lama_fp32.onnx?download=true'
        Hash = '1faef5301d78db7dda502fe59966957ec4b79dd64e16f03ed96913c7a4eb68d6'
    }
)

foreach ($model in $models) {
    $target = Join-Path $modelFolder $model.Name
    if (Test-Path -LiteralPath $target) {
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $model.Hash) {
            throw "An existing file differs from the verified model: $target"
        }
        continue
    }

    $temporary = "$target.$([guid]::NewGuid()).download"
    try {
        Write-Host "Downloading $($model.Name)"
        curl.exe --fail --location --silent --show-error --retry 2 --max-time 180 --output $temporary $model.Uri
        if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash -ne $model.Hash) {
            throw "Could not download and verify $($model.Name)"
        }
        Move-Item -LiteralPath $temporary -Destination $target
    }
    finally {
        if (Test-Path -LiteralPath $temporary) {
            Remove-Item -LiteralPath $temporary
        }
    }
}

Write-Host $modelFolder
