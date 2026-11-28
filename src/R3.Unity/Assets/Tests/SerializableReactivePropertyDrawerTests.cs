using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace R3.Tests
{
    public class SerializableReactivePropertyDrawerTests
    {
        private sealed class Host : ScriptableObject
        {
            [SerializeField]
            public Dictionary<string, SerializableReactiveProperty<bool>> flagsDict = new()
            {
                { "z", new() }, { "a", new() }, { "m", new() }
            };
        }

        private sealed class DrawerWindow : EditorWindow
        {
            public SerializedProperty Property { get; set; }

            private void OnGUI()
            {
                EditorGUI.PropertyField(new Rect(0, 0, 100, EditorGUIUtility.singleLineHeight), Property, GUIContent.none);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EditingDictionaryValueNotifiesItsSubscriber(bool duplicatePrecedingKey)
        {
            Assume.That(SystemInfo.graphicsDeviceType, Is.Not.EqualTo(GraphicsDeviceType.Null), "EditorWindow input requires a graphics device");
            var Target = ScriptableObject.CreateInstance<Host>();
            var Window = ScriptableObject.CreateInstance<DrawerWindow>();
            try
            {
                using var SerializedTarget = new SerializedObject(Target);
                using var DictionaryProperty = SerializedTarget.FindProperty(nameof(Host.flagsDict));
                if (duplicatePrecedingKey)
                {
                    DictionaryProperty.GetArrayElementAtIndex(1).FindPropertyRelative("key").stringValue = "z";
                    SerializedTarget.ApplyModifiedProperties();
                    SerializedTarget.Update();
                }

                var ReceivedList = new List<bool>();
                var NeighborList = new List<bool>();
                using var Subscription = Target.flagsDict["m"].Subscribe(ReceivedList.Add);
                using var Neighbor = Target.flagsDict["z"].Subscribe(NeighborList.Add);
                Window.Property = DictionaryProperty.GetArrayElementAtIndex(2).FindPropertyRelative("value");
                Window.ShowUtility();
                var Click = new Event { type = EventType.MouseDown, mousePosition = new Vector2(7, 8), button = 0 };
                Window.SendEvent(Click);
                Click.type = EventType.MouseUp;
                Window.SendEvent(Click);

                Assert.That(Target.flagsDict["m"].Value, Is.True);
                Assert.That(ReceivedList, Is.EqualTo(new[] { false, true }));
                Assert.That(NeighborList, Is.EqualTo(new[] { false }));
            }
            finally
            {
                Window.Close();
                Object.DestroyImmediate(Target);
            }
        }
    }
}
