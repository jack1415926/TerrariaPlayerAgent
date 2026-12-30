using System;
using System.Reflection;

namespace TerrariaPlayerAgent.Common;

// Optional native helpers must match the installed signature before planning any input.
internal static class NativeMethods
{
    internal static MethodInfo? Find(Type owner, string name, BindingFlags scope, Type result, params Type[] parameters)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.ExactBinding;
        try
        {
            var method = owner.GetMethod(name, 0, flags | scope, null, parameters, null);
            return method?.ReturnType == result ? method : null;
        }
        catch (AmbiguousMatchException) { return null; }
    }
}
