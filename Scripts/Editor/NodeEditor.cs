using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
#if ODIN_INSPECTOR
using Sirenix.OdinInspector.Editor;
using Sirenix.Utilities;
using Sirenix.Utilities.Editor;
#endif
#if UNITY_2019_1_OR_NEWER && USE_ADVANCED_GENERIC_MENU
using GenericMenu = XNodeEditor.AdvancedGenericMenu;
#endif

namespace XNodeEditor {
    /// <summary> Base class to derive custom Node editors from. Use this to create your own custom inspectors and editors for your nodes. </summary>
    [CustomNodeEditor(typeof(XNode.Node))]
    public class NodeEditor : XNodeEditor.Internal.NodeEditorBase<NodeEditor, NodeEditor.CustomNodeEditorAttribute, XNode.Node> {

        /// <summary> Fires every whenever a node was modified through the editor </summary>
        public static Action<XNode.Node> onUpdateNode;
        public readonly static Dictionary<XNode.NodePort, Vector2> portPositions = new Dictionary<XNode.NodePort, Vector2>();

#if ODIN_INSPECTOR
        protected internal static bool inNodeEditor = false;
#endif

        public virtual void OnHeaderGUI() {
            GUILayout.Label(target.name, NodeEditorResources.styles.nodeHeader, GUILayout.Height(30));
        }

        /// <summary> Draws standard field editors for all public fields </summary>
        public virtual void OnBodyGUI() {
#if ODIN_INSPECTOR
            inNodeEditor = true;
#endif

            // Unity specifically requires this to save/update any serial object.
            // serializedObject.Update(); must go at the start of an inspector gui, and
            // serializedObject.ApplyModifiedProperties(); goes at the end.
            serializedObject.Update();
            string[] excludes = { "m_Script", "graph", "position", "ports" };

#if ODIN_INSPECTOR
            try
            {
#if ODIN_INSPECTOR_3
                objectTree.BeginDraw( true );
#else
                InspectorUtilities.BeginDrawPropertyTree(objectTree, true);
#endif
            }
            catch ( ArgumentNullException )
            {
#if ODIN_INSPECTOR_3
                objectTree.EndDraw();
#else
                InspectorUtilities.EndDrawPropertyTree(objectTree);
#endif
                NodeEditor.DestroyEditor(this.target);
                return;
            }

            GUIHelper.PushLabelWidth( EditorGUIUtility.labelWidth );
            try {
#if ODIN_INSPECTOR_3
                if (Event.current.type == EventType.Layout) RefreshInvalidUnityDrawers();
                objectTree.DrawProperties();
#else
                objectTree.Draw( true );
#endif
            } finally {
                try {
#if ODIN_INSPECTOR_3
                    objectTree.EndDraw();
#else
                    InspectorUtilities.EndDrawPropertyTree(objectTree);
#endif
                } finally {
                    GUIHelper.PopLabelWidth();
                }
            }
#else

            // Iterate through serialized properties and draw them like the Inspector (But with ports)
            SerializedProperty iterator = serializedObject.GetIterator();
            bool enterChildren = true;
            while (iterator.NextVisible(enterChildren)) {
                enterChildren = false;
                if (excludes.Contains(iterator.name)) continue;
                NodeEditorGUILayout.PropertyField(iterator, true);
            }
#endif

            // Iterate through dynamic ports and draw them in the order in which they are serialized
            foreach (XNode.NodePort dynamicPort in target.DynamicPorts) {
                if (NodeEditorGUILayout.IsDynamicPortListPort(dynamicPort)) continue;
                NodeEditorGUILayout.PortField(dynamicPort);
            }

            serializedObject.ApplyModifiedProperties();

#if ODIN_INSPECTOR
            // Call repaint so that the graph window elements respond properly to layout changes coming from Odin
            if (GUIHelper.RepaintRequested) {
                GUIHelper.ClearRepaintRequest();
                window.Repaint();
            }
#endif

#if ODIN_INSPECTOR
            inNodeEditor = false;
#endif
        }

#if ODIN_INSPECTOR_3
        private static readonly FieldInfo unityPropertyDrawersField = typeof(UnityEditor.Editor).Assembly
            .GetType("UnityEditor.PropertyHandler")?.GetField("m_PropertyDrawers", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly Dictionary<Type, FieldInfo> unityHandlerFields = new Dictionary<Type, FieldInfo>();

        private void RefreshInvalidUnityDrawers() {
            if (unityPropertyDrawersField == null) return;

            List<InspectorProperty> invalidProperties = null;
            foreach (InspectorProperty property in objectTree.EnumerateTree(true, true)) {
                foreach (OdinDrawer drawer in property.GetActiveDrawerChain().BakedDrawerArray) {
                    Type drawerType = drawer.GetType();
                    if (drawerType.Assembly != typeof(PropertyTree).Assembly) continue;
                    FieldInfo handlerField;
                    if (!unityHandlerFields.TryGetValue(drawerType, out handlerField)) {
                        FieldInfo drawerField = drawerType.GetField("drawer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        handlerField = drawerField != null && typeof(PropertyDrawer).IsAssignableFrom(drawerField.FieldType)
                            ? drawerType.GetField("propertyHandler", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                            : null;
                        unityHandlerFields.Add(drawerType, handlerField);
                    }
                    if (handlerField == null) continue;
                    object handler = handlerField.GetValue(drawer);
                    if (handler == null || !unityPropertyDrawersField.DeclaringType.IsInstanceOfType(handler)) continue;

                    // Inspector rebuilds can dispose Unity's cached handler while Odin still holds it.
                    System.Collections.IList drawers = unityPropertyDrawersField.GetValue(handler) as System.Collections.IList;
                    if (drawers == null || drawers.Count != 0) continue;
                    if (invalidProperties == null) invalidProperties = new List<InspectorProperty>();
                    if (!invalidProperties.Any(parent => parent.IsParentOf(property))) invalidProperties.Add(property);
                    break;
                }
            }

            // Refresh after enumeration, at a Layout boundary, without discarding the whole tree.
            if (invalidProperties != null) {
                foreach (InspectorProperty property in invalidProperties) property.RefreshSetup();
            }
        }
#endif

        public virtual int GetWidth() {
            Type type = target.GetType();
            int width;
            if (type.TryGetAttributeWidth(out width)) return width;
            else return 208;
        }

        /// <summary> Fit visible field labels within the node while leaving room for their values. </summary>
        public virtual float GetLabelWidth() {
            // Updating a SerializedObject discards pending edits from custom editors.
            if (!serializedObject.hasModifiedProperties) serializedObject.UpdateIfRequiredOrScript();

            float labelWidth = 84f;
            float indentWidth;
            int previousIndent = EditorGUI.indentLevel;
            try {
                EditorGUI.indentLevel = 1;
                indentWidth = EditorGUI.IndentedRect(new Rect()).x;
            } finally {
                EditorGUI.indentLevel = previousIndent;
            }

            GUIContent label = new GUIContent();
            HashSet<long> visitedReferences = new HashSet<long>();
            using (SerializedProperty iterator = serializedObject.GetIterator()) {
                bool enterChildren = true;
                while (iterator.NextVisible(enterChildren)) {
                    // Measure folded descendants too; Odin and Unity keep separate expansion states.
                    enterChildren = true;
                    string propertyName = iterator.name;
                    if (iterator.depth == 0 && (propertyName == "m_Script" || propertyName == "graph" || propertyName == "position" || propertyName == "ports")) {
                        enterChildren = false;
                        continue;
                    }
                    // Managed references can contain cycles; only visit each object's children once.
                    if (iterator.propertyType == SerializedPropertyType.ManagedReference && !visitedReferences.Add(iterator.managedReferenceId)) enterChildren = false;
                    label.text = iterator.displayName;
                    float indentation = (iterator.depth + (iterator.hasVisibleChildren ? 1 : 0)) * indentWidth;
                    labelWidth = Mathf.Max(labelWidth, EditorStyles.label.CalcSize(label).x + indentation + 8f);
                }
            }

            float maxLabelWidth = Mathf.Max(1f, GetWidth() - GetBodyStyle().padding.horizontal - 64f);
            return Mathf.Min(labelWidth, maxLabelWidth);
        }

        /// <summary> Returns color for target node </summary>
        public virtual Color GetTint() {
            // Try get color from [NodeTint] attribute
            Type type = target.GetType();
            Color color;
            if (type.TryGetAttributeTint(out color)) return color;
            // Return default color (grey)
            else return NodeEditorPreferences.GetSettings().tintColor;
        }

        public virtual GUIStyle GetBodyStyle() {
            return NodeEditorResources.styles.nodeBody;
        }

        public virtual GUIStyle GetBodyHighlightStyle() {
            return NodeEditorResources.styles.nodeHighlight;
        }

        /// <summary> Override to display custom node header tooltips </summary>
        public virtual string GetHeaderTooltip() {
            return null;
        }

        /// <summary> Add items for the context menu when right-clicking this node. Override to add custom menu items. </summary>
        public virtual void AddContextMenuItems(GenericMenu menu) {
            bool canRemove = true;
            // Actions if only one node is selected
            if (Selection.objects.Length == 1 && Selection.activeObject is XNode.Node) {
                XNode.Node node = Selection.activeObject as XNode.Node;
                menu.AddItem(new GUIContent("Move To Top"), false, () => NodeEditorWindow.current.MoveNodeToTop(node));
                menu.AddItem(new GUIContent("Rename"), false, NodeEditorWindow.current.RenameSelectedNode);

                canRemove = NodeGraphEditor.GetEditor(node.graph, NodeEditorWindow.current).CanRemove(node);
            }

            // Add actions to any number of selected nodes
            menu.AddItem(new GUIContent("Copy"), false, NodeEditorWindow.current.CopySelectedNodes);
            menu.AddItem(new GUIContent("Duplicate"), false, NodeEditorWindow.current.DuplicateSelectedNodes);

            if (canRemove) menu.AddItem(new GUIContent("Remove"), false, NodeEditorWindow.current.RemoveSelectedNodes);
            else menu.AddItem(new GUIContent("Remove"), false, null);

            // Custom sctions if only one node is selected
            if (Selection.objects.Length == 1 && Selection.activeObject is XNode.Node) {
                XNode.Node node = Selection.activeObject as XNode.Node;
                menu.AddCustomContextMenuItems(node);
            }
        }

        /// <summary> Rename the node asset. This will trigger a reimport of the node. </summary>
        public void Rename(string newName) {
            if (newName == null || newName.Trim() == "") newName = NodeEditorUtilities.NodeDefaultName(target.GetType());
            target.name = newName;
            OnRename();
            AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(target));
        }

        /// <summary> Called after this node's name has changed. </summary>
        public virtual void OnRename() { }

        [AttributeUsage(AttributeTargets.Class)]
        public class CustomNodeEditorAttribute : Attribute,
        XNodeEditor.Internal.NodeEditorBase<NodeEditor, NodeEditor.CustomNodeEditorAttribute, XNode.Node>.INodeEditorAttrib {
            private Type inspectedType;
            /// <summary> Tells a NodeEditor which Node type it is an editor for </summary>
            /// <param name="inspectedType">Type that this editor can edit</param>
            public CustomNodeEditorAttribute(Type inspectedType) {
                this.inspectedType = inspectedType;
            }

            public Type GetInspectedType() {
                return inspectedType;
            }
        }
    }
}
