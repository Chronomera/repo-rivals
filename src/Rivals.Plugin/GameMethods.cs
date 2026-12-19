using System.Reflection;
using Photon.Pun;
using Photon.Voice.PUN;
using Photon.Voice.Unity;

namespace Rivals.Plugin;

internal static class GameMethods
{
    public static Type ResolveType(string name) => name switch
    {
        "Photon.Voice.PUN.PunVoiceClient" => typeof(PunVoiceClient),
        "Photon.Voice.Unity.VoiceConnection" => typeof(VoiceConnection),
        "Photon.Pun.PhotonNetwork" => typeof(PhotonNetwork),
        _ => typeof(GameManager).Assembly.GetType(name, throwOnError: true)!
    };

    public static MethodInfo Resolve(ProbeTarget target) => ResolveType(target.Type)
        .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
        .Single(method => method.Name == target.Method && method.GetParameters().Select(parameter => Signature(parameter.ParameterType))
            .SequenceEqual(target.Parameters, StringComparer.Ordinal));

    private static string Signature(Type type) => type.IsGenericType
        ? type.GetGenericTypeDefinition().FullName + "[" + string.Join(",", type.GetGenericArguments().Select(Signature)) + "]"
        : type.FullName!;
}
