# 只校验源文件，不运行签到。基线 v1.6.0 c85153054398cc007e005241b820a9dbf68dd39f
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$expected = @{
    'api/UPSTREAM.txt' = 'c295a67fe30eb9feca9ad73306eb3cd70a8483c120872fef777f38a1e4d19ff0'
    'api/bridge-state.js' = 'e6be5901a184d88fd5ce24adf4cc21aad8b2212350c4fabd0281badb5dfa1e4d'
    'api/bridge.js' = '021f02e58f29da7312fa1ff813ec7217bab7489f43dd01720309509ebf0089cb'
    'api/index.js' = 'f3399d0783a919e89b3f270f62bc6b67270573d8e0e8ec16d12bd91be0d0b6ae'
    'api/lib/api.js' = '01d9f584c62505eb2e0f0f4ecc37377ef46d524ba7fc212c11e3e24c96aa2f91'
    'api/lib/auth-chain.js' = '43a253d585639b9a8429cceef320e6759236af13830b8a094315d96551917c8c'
    'api/lib/encrypt.js' = '537b3001563b73a0419f82e0153e3c4f7578e05cddc3c2a41ebd5931eefd32e1'
    'api/lib/geo.js' = '445fde6dc71787bee0b9fbe6d5a54ef497e7dedb5ad3c8254e0c6de0497dde73'
    'api/lib/notify.js' = '17b923777826b2e82d85d5b22fb625c4fb14d036385211662ce0a8ae97949d66'
    'api/lib/sso.js' = 'eb44cc370cf65c1d726d30c9af9060dd55c4351d12265d1e2d1528b84162f6eb'
    'api/lib/store.js' = '108c1f85f45076938521e8b8e888f6e8ff1dc905233d3156a1f459f8984221b9'
    'api/lib/util.js' = 'b0d136babef9b2dee0a61988a278dbfdee813fe75ca2915546749537743c991c'
    'src/ApiBackend.cs' = '8b1b2dc1b9089090db76c619bcb103681d6e6467b5f963e2aea13013193fef1d'
    'src/Operation.cs' = '8623429ca64b0b6daf527ae229670648d95e7fd22db83f6b5703d25c0589ecbc'
    'tests/ApiBridgeTests.cjs' = 'fadcaf6c29b2f2d3b141253abbccc1aef9a6a04c9c8861a0ed16dccde3f14352'
    'tests/SchedulerTests.cs' = 'e858a4bd782a0d0b2d27fe6a58140f6cb7d83f3595e395c5b01996d49af83291'
    'tests/SmsLoginTests.cjs' = '1e4b53c78182f4091f26f64fdec85b5d0831b5e11e11da084a90449e33a156ba'
}
foreach ($item in $expected.GetEnumerator()) {
    $actual = Get-FileHash -LiteralPath (Join-Path $root $item.Key) -Algorithm SHA256
    if ($actual.Hash -ne $item.Value) { throw ("核心文件偏离 v1.6.0 基线 " + $item.Key) }
}
$source = [IO.File]::ReadAllText((Join-Path $root 'src/Assistant.cs'))
$start = $source.IndexOf('static class Rules {', [StringComparison]::Ordinal)
$engine = $source.IndexOf('class Engine {', [StringComparison]::Ordinal)
$end = $source.IndexOf("`n}`n", $engine, [StringComparison]::Ordinal)
if ($start -lt 0 -or $engine -le $start -or $end -lt $engine) { throw '无法定位签到内核' }
$algorithm = [Security.Cryptography.SHA256]::Create()
try {
    $bytes = [Text.Encoding]::UTF8.GetBytes($source.Substring($start,$end + 3 - $start))
    $digest = [BitConverter]::ToString($algorithm.ComputeHash($bytes)).Replace('-','')
    if ($digest -ne 'd983218f55331a6b7e2f0e5f1d26cda265e32decb461a80d0f385c094f0922a9') { throw '签到规则或调度实现偏离 v1.6.0 基线' }
} finally { $algorithm.Dispose() }
Write-Output "v1.6.0 核心一致性校验通过（$($expected.Count) 个文件和 Rules、Engine）。"
