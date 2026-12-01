using UnityEditor;
using UnityEngine;

namespace HandMagicTest.Editor
{
    public static class HandMagicMenu
    {
        [MenuItem("Tools/HandMagic/Setup Test Arena in Scene")]
        public static void SetupTestArenaInScene()
        {
            if (Object.FindAnyObjectByType<HandMagicController>() != null)
            {
                Debug.Log("[HandMagic] Test arenasi sahnede zaten mevcut.");
                return;
            }

            HandMagicArenaBuilder.BuildArena();
            Debug.Log("[HandMagic] Test arenasi sahneye eklendi.");
        }
    }
}
