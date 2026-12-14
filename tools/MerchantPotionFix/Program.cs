using Mono.Cecil;
using Mono.Cecil.Cil;

const string animationState = "MegaCrit.Sts2.Core.Bindings.MegaSpine.MegaAnimationState";
const string trackEntry = "MegaCrit.Sts2.Core.Bindings.MegaSpine.MegaTrackEntry";
const string patchType = "Merchant2CuteII.script.MerchantRoomFoulPotionPatch";
const string merchantRoom = "MegaCrit.Sts2.Core.Nodes.Rooms.NMerchantRoom";

if (args.Length != 3 || File.Exists(args[2]))
    throw new ArgumentException("Usage: MerchantPotionFix <original Merchant2CuteII.dll> <sts2.dll> <new output DLL>");

using var original = ModuleDefinition.ReadModule(args[0]);
using var game = ModuleDefinition.ReadModule(args[1]);
if (original.Assembly.Name.Name != "Merchant2CuteII" || game.Assembly.Name.Name != "sts2")
    throw new InvalidOperationException("Unexpected input assembly.");

var prefix = original.GetType(patchType).Methods.Single(method =>
    method.Name == "Prefix" && method.IsStatic && method.ReturnType.MetadataType == MetadataType.Boolean
    && method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName == merchantRoom);
var replacement = game.GetType(animationState).Methods.Single(method =>
    IsAnimationCall(method) && method.ReturnType.MetadataType == MetadataType.Void);
var call = prefix.Body.Instructions.Single(instruction =>
    instruction.OpCode == OpCodes.Callvirt && instruction.Operand is MethodReference method
    && IsAnimationCall(method) && method.ReturnType.FullName == trackEntry);
var discard = call.Next;
if (discard?.OpCode != OpCodes.Pop)
    throw new InvalidOperationException("The old return value must be discarded.");

call.Operand = original.ImportReference(replacement);
discard.OpCode = OpCodes.Nop;
original.Write(args[2]);

static bool IsAnimationCall(MethodReference method) =>
    method.DeclaringType.FullName == "MegaCrit.Sts2.Core.Bindings.MegaSpine.MegaAnimationState"
    && method.Name == "SetAnimation" && method.HasThis
    && method.Parameters.Select(parameter => parameter.ParameterType.MetadataType)
        .SequenceEqual([MetadataType.String, MetadataType.Boolean, MetadataType.Int32]);
