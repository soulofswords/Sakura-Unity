using System;
using UnityEditor.Rendering;
using UnityEngine;

namespace Sakura.Unity.Editor
{
    // Imported avatars select these materials at runtime, after URP has inspected the build scenes.
    public sealed class SakuraVrmShaderVariants : IVariantStripper<Shader, ShaderSnippetData>
    {
        public bool active => true;

        public bool CanRemoveVariant(Shader shader, ShaderSnippetData pass, ShaderCompilerData variant)
        {
            return shader.name != "VRM10/Universal Render Pipeline/MToon10" ||
                pass.passName != "UniversalForward";
        }
    }
}

