using Microsoft.CodeAnalysis;
using System;
using System.Activities.Presentation.Hosting;
using System.Activities.Presentation.Model;
using System.Activities.Presentation.View;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Activities;
using System.Windows;

namespace RehostedWorkflowDesigner.CSharpExpressionEditor
{
    public class RoslynExpressionEditorService : IExpressionEditorService
    {
        private readonly HashSet<RoslynExpressionEditorInstance> editors = new HashSet<RoslynExpressionEditorInstance>();
        private readonly Dictionary<string, MetadataReference> references = new Dictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);
        private string[] assemblyNames = new string[0];
        private string[] namespaces = new string[0];

        public void CloseExpressionEditors()
        {
            foreach (var editor in editors.ToArray())
                editor.Close();
        }

        public IExpressionEditorInstance CreateExpressionEditor(AssemblyContextControlItem assemblies, ImportedNamespaceContextItem importedNamespaces, List<ModelItem> variables, string text)
        {
            return CreateExpressionEditor(assemblies, importedNamespaces, variables, text, null, Size.Empty);
        }

        public IExpressionEditorInstance CreateExpressionEditor(AssemblyContextControlItem assemblies, ImportedNamespaceContextItem importedNamespaces, List<ModelItem> variables, string text, Size initialSize)
        {
            return CreateExpressionEditor(assemblies, importedNamespaces, variables, text, null, initialSize);
        }

        public IExpressionEditorInstance CreateExpressionEditor(AssemblyContextControlItem assemblies, ImportedNamespaceContextItem importedNamespaces, List<ModelItem> variables, string text, Type expressionType)
        {
            return CreateExpressionEditor(assemblies, importedNamespaces, variables, text, expressionType, Size.Empty);
        }

        public IExpressionEditorInstance CreateExpressionEditor(AssemblyContextControlItem assemblies, ImportedNamespaceContextItem importedNamespaces, List<ModelItem> variables, string text, Type expressionType, Size initialSize)
        {
            UpdateContext(assemblies, importedNamespaces);
            return CreateEditor(variables, Enumerable.Empty<DynamicActivityProperty>(), text, expressionType, initialSize);
        }

        internal IExpressionEditorInstance CreateEditor(List<ModelItem> variables, IEnumerable<DynamicActivityProperty> arguments,
            string text, Type expressionType, Size initialSize)
        {
            var locations = (variables ?? new List<ModelItem>())
                .Select(item => item.GetCurrentValue()).OfType<LocationReference>()
                .Select(location => new KeyValuePair<string, Type>(location.Name, location.Type))
                .Concat(arguments.Where(argument => argument.Type != null && typeof(Argument).IsAssignableFrom(argument.Type))
                    .Select(argument => new KeyValuePair<string, Type>(argument.Name, argument.Type.GetGenericArguments().FirstOrDefault())))
                .Where(location => !string.IsNullOrWhiteSpace(location.Key) && location.Value != null)
                .GroupBy(location => location.Key, StringComparer.Ordinal).Select(group => group.First()).ToArray();
            var assemblies = new HashSet<Assembly> { typeof(object).Assembly, typeof(Uri).Assembly, typeof(Enumerable).Assembly };
            foreach (var type in locations.Select(location => location.Value).Concat(new[] { expressionType }))
                AddTypeAssemblies(type, assemblies);
            foreach (var name in assemblyNames)
            {
                try { assemblies.Add(Assembly.Load(name)); }
                catch (Exception ex) when (ex is IOException || ex is BadImageFormatException || ex is ArgumentException)
                {
                    System.Diagnostics.Trace.WriteLine(ex.Message);
                }
            }

            var metadata = new List<MetadataReference>();
            foreach (var assembly in assemblies.Where(assembly => !assembly.IsDynamic))
            {
                var path = assembly.Location;
                if (string.IsNullOrEmpty(path))
                    continue;
                if (!references.TryGetValue(path, out var reference))
                {
                    try { references[path] = reference = MetadataReference.CreateFromFile(path); }
                    catch (Exception ex) when (ex is IOException || ex is BadImageFormatException || ex is UnauthorizedAccessException)
                    {
                        System.Diagnostics.Trace.WriteLine(ex.Message);
                        continue;
                    }
                }
                metadata.Add(reference);
            }
            var context = new CSharpCompletionContext(locations, namespaces, metadata, expressionType);
            var editor = new RoslynExpressionEditorInstance(initialSize, text, context);
            editors.Add(editor);
            editor.Closing += (sender, args) => editors.Remove(editor);
            return editor;
        }

        public void UpdateContext(AssemblyContextControlItem assemblies, ImportedNamespaceContextItem importedNamespaces)
        {
            assemblyNames = assemblies?.AllAssemblyNamesInContext?.Distinct().ToArray() ?? new string[0];
            namespaces = importedNamespaces?.ImportedNamespaces?.Distinct().ToArray() ?? new string[0];
            foreach (var editor in editors)
                editor.CancelCompletion();
        }

        private static void AddTypeAssemblies(Type type, HashSet<Assembly> assemblies)
        {
            if (type == null)
                return;
            assemblies.Add(type.Assembly);
            if (type.HasElementType)
                AddTypeAssemblies(type.GetElementType(), assemblies);
            foreach (var argument in type.GetGenericArguments())
                AddTypeAssemblies(argument, assemblies);
        }
    }
}
