param([Parameter(Mandatory=$true)][string]$GameDirPath)
$ErrorActionPreference = "Stop"
$projDir = $PSScriptRoot
$inputDll = Join-Path $projDir "original/Booba-Necrobinder-Mod.dll"
$outputDll = Join-Path $projDir "output/Booba-Necrobinder-Mod.dll"
if (Test-Path -LiteralPath $outputDll) { throw "Output already exists" }
New-Item -ItemType Directory -Force -Path (Join-Path $projDir "output") | Out-Null
$gameDir = Join-Path $GameDirPath "data_sts2_windows_x86_64"

$cecilPath = Get-ChildItem "$env:USERPROFILE\.nuget\packages\mono.cecil" -Recurse -Filter "Mono.Cecil.dll" |
    Where-Object { $_.FullName -match "net40" } |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $cecilPath) {
    throw "Mono.Cecil.dll (net40) not found under $env:USERPROFILE\.nuget\packages\mono.cecil"
}
Add-Type -Path $cecilPath

$net9Dir = Get-ChildItem "C:\Program Files\dotnet\shared\Microsoft.NETCore.App" -Directory |
    Where-Object { $_.Name -like "9.*" } |
    Sort-Object Name -Descending |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $net9Dir) {
    throw ".NET 9 shared framework directory not found"
}

$resolver = New-Object Mono.Cecil.DefaultAssemblyResolver
$resolver.AddSearchDirectory($gameDir)
$resolver.AddSearchDirectory($net9Dir)
$rp = New-Object Mono.Cecil.ReaderParameters
$rp.AssemblyResolver = $resolver

$sts2 = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $gameDir "sts2.dll"), $rp)
$mod = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($inputDll, $rp)

try {
    # Verify TypeSystem uses System.Runtime (not mscorlib)
    Write-Output "Mod TypeSystem Int32 scope: $($mod.MainModule.TypeSystem.Int32.Scope.Name)"
    Write-Output "Mod TypeSystem String scope: $($mod.MainModule.TypeSystem.String.Scope.Name)"

    # 1. Resolve MegaAnimationState::SetAnimation(string, bool, int) -> void from sts2.dll
    $masType = $sts2.MainModule.GetType("MegaCrit.Sts2.Core.Bindings.MegaSpine.MegaAnimationState")
    $sts2SetAnimDef = $masType.Methods | Where-Object {
        $_.Name -eq "SetAnimation" -and
        $_.ReturnType.FullName -eq "System.Void" -and
        $_.Parameters.Count -eq 3 -and
        $_.Parameters[0].ParameterType.FullName -eq "System.String" -and
        $_.Parameters[1].ParameterType.FullName -eq "System.Boolean" -and
        $_.Parameters[2].ParameterType.FullName -eq "System.Int32"
    } | Select-Object -First 1
    if (-not $sts2SetAnimDef) { throw "Could not find void MegaAnimationState::SetAnimation(string, bool, int) in sts2.dll" }
    $voidSetAnimRef = $mod.MainModule.ImportReference($sts2SetAnimDef)

    # 2. Resolve MegaSkeletonDataResource::GetAnimationNames() -> IReadOnlyList<string> from sts2.dll
    $msdrType = $sts2.MainModule.GetType("MegaCrit.Sts2.Core.Bindings.MegaSpine.MegaSkeletonDataResource")
    $sts2GetAnimNamesDef = $msdrType.Methods | Where-Object {
        $_.Name -eq "GetAnimationNames" -and $_.Parameters.Count -eq 0
    } | Select-Object -First 1
    if (-not $sts2GetAnimNamesDef) { throw "Could not find MegaSkeletonDataResource::GetAnimationNames() in sts2.dll" }
    $getAnimNamesRef = $mod.MainModule.ImportReference($sts2GetAnimNamesDef)

    # Obtain IReadOnlyList<string> directly from imported ReturnType (scoped to System.Runtime 9.0.0.0)
    $iReadOnlyListString = [Mono.Cecil.GenericInstanceType]$getAnimNamesRef.ReturnType
    if (-not $iReadOnlyListString) { throw "GetAnimationNames return type is not GenericInstanceType" }
    Write-Output "IReadOnlyList<string> scope: $($iReadOnlyListString.ElementType.Scope.Name)"

    # Build IReadOnlyList<string>::get_Item(int32)
    $iReadOnlyListDef = $iReadOnlyListString.ElementType.Resolve()
    if (-not $iReadOnlyListDef) { throw "Failed to resolve IReadOnlyList<T>" }
    $getItemDef = $iReadOnlyListDef.Methods | Where-Object { $_.Name -eq "get_Item" -and $_.Parameters.Count -eq 1 } | Select-Object -First 1
    if (-not $getItemDef) { throw "Failed to find IReadOnlyList<T>::get_Item" }
    $getItemRef = New-Object Mono.Cecil.MethodReference("get_Item", $iReadOnlyListDef.GenericParameters[0], $iReadOnlyListString)
    $getItemRef.HasThis = $true
    $getItemRef.Parameters.Add((New-Object Mono.Cecil.ParameterDefinition($mod.MainModule.TypeSystem.Int32)))
    $getItemRef = $mod.MainModule.ImportReference($getItemRef)

    # Build IReadOnlyCollection<string>::get_Count()
    $iReadOnlyCollIf = $iReadOnlyListDef.Interfaces | Where-Object { $_.InterfaceType.Name -like "IReadOnlyCollection*" } | Select-Object -First 1
    if (-not $iReadOnlyCollIf) { throw "Failed to find IReadOnlyCollection<T> interface on IReadOnlyList<T>" }
    $iReadOnlyCollDef = $iReadOnlyCollIf.InterfaceType.GetElementType().Resolve()
    if (-not $iReadOnlyCollDef) { throw "Failed to resolve IReadOnlyCollection<T>" }
    $iReadOnlyCollString = New-Object Mono.Cecil.GenericInstanceType($mod.MainModule.ImportReference($iReadOnlyCollDef))
    $iReadOnlyCollString.GenericArguments.Add($mod.MainModule.TypeSystem.String)
    $getCountRef = New-Object Mono.Cecil.MethodReference("get_Count", $mod.MainModule.TypeSystem.Int32, $iReadOnlyCollString)
    $getCountRef.HasThis = $true
    $getCountRef = $mod.MainModule.ImportReference($getCountRef)

    # Patch 1: All SetAnimation call sites across all types/methods
    $setAnimPatched = 0
    foreach ($t in $mod.MainModule.Types) {
        foreach ($m in $t.Methods) {
            if (-not $m.HasBody) { continue }
            $insList = $m.Body.Instructions
            for ($i = 0; $i -lt $insList.Count; $i++) {
                $ins = $insList[$i]
                if ($ins.Operand -is [Mono.Cecil.MethodReference]) {
                    $mr = [Mono.Cecil.MethodReference]$ins.Operand
                    if ($mr.DeclaringType.FullName -eq "MegaCrit.Sts2.Core.Bindings.MegaSpine.MegaAnimationState" -and
                        $mr.Name -eq "SetAnimation" -and
                        $mr.ReturnType.FullName -ne "System.Void") {
                        if ($i + 1 -ge $insList.Count -or $insList[$i + 1].OpCode -ne [Mono.Cecil.Cil.OpCodes]::Pop) {
                            throw "SetAnimation at $($m.FullName) IL_$($ins.Offset.ToString('x4')) is NOT followed by pop!"
                        }
                        $ins.Operand = $voidSetAnimRef
                        $insList[$i + 1].OpCode = [Mono.Cecil.Cil.OpCodes]::Nop
                        $insList[$i + 1].Operand = $null
                        $setAnimPatched++
                        Write-Output "Patched SetAnimation + pop -> Nop in $($m.FullName) @ IL_$($ins.Offset.ToString('x4'))"
                    }
                }
            }
        }
    }
    Write-Output "Total SetAnimation sites patched: $setAnimPatched"

    # Patch 2: NSpineAutoPlayer::_Ready() GetAnimations -> GetAnimationNames
    $nsapType = $mod.MainModule.GetType("MegaCrit.Sts2.Core.Nodes.Animation.NSpineAutoPlayer")
    $readyMethod = $nsapType.Methods | Where-Object { $_.Name -eq "_Ready" } | Select-Object -First 1
    if (-not $readyMethod -or -not $readyMethod.HasBody) { throw "Could not find NSpineAutoPlayer::_Ready()" }

    $v2 = $readyMethod.Body.Variables[2]
    if ($v2.VariableType.FullName -notlike "Godot.Collections.Array*") {
        throw "Unexpected V_2 type in NSpineAutoPlayer::_Ready(): $($v2.VariableType.FullName)"
    }
    $v2.VariableType = $iReadOnlyListString

    $readyIns = $readyMethod.Body.Instructions
    $getAnimReplaced = 0
    $getCountReplaced = 0
    $getItemReplaced = 0

    for ($i = 0; $i -lt $readyIns.Count; $i++) {
        $ins = $readyIns[$i]
        if ($ins.Operand -is [Mono.Cecil.MethodReference]) {
            $mr = [Mono.Cecil.MethodReference]$ins.Operand
            if ($mr.DeclaringType.FullName -eq "MegaCrit.Sts2.Core.Bindings.MegaSpine.MegaSkeletonDataResource" -and
                $mr.Name -eq "GetAnimations") {
                $ins.Operand = $getAnimNamesRef
                $getAnimReplaced++
                Write-Output "Patched GetAnimations -> GetAnimationNames @ IL_$($ins.Offset.ToString('x4'))"
            }
            elseif ($mr.DeclaringType.FullName -like "Godot.Collections.Array*Godot.GodotObject*" -and
                    $mr.Name -eq "get_Count") {
                $ins.Operand = $getCountRef
                $getCountReplaced++
                Write-Output "Patched Array::get_Count -> IReadOnlyCollection<string>::get_Count @ IL_$($ins.Offset.ToString('x4'))"
            }
            elseif ($mr.DeclaringType.FullName -like "Godot.Collections.Array*Godot.GodotObject*" -and
                    $mr.Name -eq "get_Item") {
                if ($i + 3 -ge $readyIns.Count) { throw "Unexpected instructions after get_Item" }
                $op1 = [Mono.Cecil.MethodReference]$readyIns[$i + 1].Operand
                $op2 = [Mono.Cecil.MethodReference]$readyIns[$i + 2].Operand
                $op3 = [Mono.Cecil.MethodReference]$readyIns[$i + 3].Operand
                if ($op1.DeclaringType.FullName -ne "Godot.Variant" -or $op1.Name -ne "op_Implicit" -or
                    $op2.DeclaringType.FullName -ne "MegaCrit.Sts2.Core.Bindings.MegaSpine.MegaAnimation" -or $op2.Name -ne ".ctor" -or
                    $op3.DeclaringType.FullName -ne "MegaCrit.Sts2.Core.Bindings.MegaSpine.MegaAnimation" -or $op3.Name -ne "GetName") {
                    throw "Unexpected instruction sequence after get_Item in NSpineAutoPlayer::_Ready()"
                }
                $ins.Operand = $getItemRef
                for ($k = 1; $k -le 3; $k++) {
                    $readyIns[$i + $k].OpCode = [Mono.Cecil.Cil.OpCodes]::Nop
                    $readyIns[$i + $k].Operand = $null
                }
                $getItemReplaced++
                Write-Output "Patched Array::get_Item + MegaAnimation::GetName -> IReadOnlyList<string>::get_Item @ IL_$($ins.Offset.ToString('x4'))"
            }
        }
    }

    if ($getAnimReplaced -ne 1 -or $getCountReplaced -ne 2 -or $getItemReplaced -ne 1) {
        throw "Unexpected patch counts in NSpineAutoPlayer::_Ready(): GetAnim=$getAnimReplaced, Count=$getCountReplaced, Item=$getItemReplaced"
    }

    $mod.Write($outputDll)
    Write-Output "Successfully wrote patched DLL to: $outputDll"
}
finally {
    $mod.Dispose()
    $sts2.Dispose()
}
