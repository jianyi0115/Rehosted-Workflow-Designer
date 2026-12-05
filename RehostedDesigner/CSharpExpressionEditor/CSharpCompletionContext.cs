using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace RehostedWorkflowDesigner.CSharpExpressionEditor
{
    internal sealed class CSharpCompletionContext
    {
        private readonly CSharpCompilation compilation;
        private readonly string prefix;

        internal CSharpCompletionContext(IEnumerable<KeyValuePair<string, Type>> locations, IEnumerable<string> namespaces,
            IEnumerable<MetadataReference> references, Type expressionType)
        {
            compilation = CSharpCompilation.Create("WorkflowExpressionCompletion", references: references);
            prefix = string.Concat(namespaces.Where(ns => !string.IsNullOrWhiteSpace(ns))
                .Select(ns => "using " + SyntaxFactory.ParseName(ns).NormalizeWhitespace().ToFullString() + ";\n"))
                + "internal static class __WorkflowExpression { private static "
                + TypeName(expressionType ?? typeof(object)) + " Evaluate("
                + string.Join(", ", locations.Where(location => SyntaxFacts.IsValidIdentifier(location.Key)
                        || SyntaxFacts.GetKeywordKind(location.Key) != SyntaxKind.None)
                    .Select(location => TypeName(location.Value) + " " + Escape(location.Key)))
                + ") { return (\n";
        }

        internal ISymbol[] FindSymbols(string text, int start, int end, bool memberOnly, CancellationToken cancellation)
        {
            // A placeholder keeps an incomplete expression bindable without guessing which syntax node precedes the caret.
            const string marker = "__wf_completion_here";
            var tree = CSharpSyntaxTree.ParseText(prefix + text.Substring(0, start) + marker + text.Substring(end)
                + "\n); } }", cancellationToken: cancellation);
            int position = prefix.Length + start;
            var token = tree.GetRoot(cancellation).FindToken(position);
            var identifier = token.Parent as IdentifierNameSyntax;
            if (token.SpanStart != position || token.ValueText != marker || identifier == null)
                return new ISymbol[0];

            var model = compilation.AddSyntaxTrees(tree).GetSemanticModel(tree);
            IEnumerable<ISymbol> symbols;
            var access = identifier.Parent as MemberAccessExpressionSyntax;
            if (access != null && access.Name == identifier)
            {
                var receiver = model.GetSymbolInfo(access.Expression, cancellation).Symbol;
                if (receiver is IAliasSymbol alias)
                    receiver = alias.Target;
                var container = receiver as INamespaceOrTypeSymbol;
                if (container != null)
                {
                    symbols = model.LookupSymbols(position, container)
                        .Where(symbol => symbol.IsStatic || symbol is INamespaceOrTypeSymbol);
                }
                else
                {
                    symbols = InstanceMembers(model, position, access.Expression, cancellation);
                }
            }
            else if (identifier.Parent is MemberBindingExpressionSyntax)
            {
                var conditional = identifier.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault();
                symbols = conditional == null ? Enumerable.Empty<ISymbol>()
                    : InstanceMembers(model, position, conditional.Expression, cancellation);
            }
            else if (!memberOnly)
            {
                symbols = model.LookupSymbols(position).Where(symbol => symbol is IParameterSymbol || symbol is ILocalSymbol
                    || symbol is INamespaceOrTypeSymbol || symbol is IAliasSymbol);
            }
            else
            {
                return new ISymbol[0];
            }

            return symbols.Where(symbol => symbol.CanBeReferencedByName && !symbol.Name.StartsWith("__WorkflowExpression", StringComparison.Ordinal))
                .OrderBy(symbol => symbol is IParameterSymbol || symbol is ILocalSymbol ? 0 : 1)
                .ThenBy(symbol => symbol.Name, StringComparer.Ordinal).ToArray();
        }

        private static IEnumerable<ISymbol> InstanceMembers(SemanticModel model, int position, ExpressionSyntax receiver, CancellationToken cancellation)
        {
            var type = model.GetTypeInfo(receiver, cancellation).Type;
            return type == null || type.TypeKind == TypeKind.Error ? Enumerable.Empty<ISymbol>()
                : model.LookupSymbols(position, type).Where(symbol => !symbol.IsStatic && !(symbol is INamespaceOrTypeSymbol));
        }

        internal static string Escape(string name)
        {
            return SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;
        }

        private static string TypeName(Type type)
        {
            if (type.IsArray)
                return TypeName(type.GetElementType()) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
            if (type.IsByRef)
                return TypeName(type.GetElementType());
            if (type.IsPointer || type.IsGenericParameter || type.ContainsGenericParameters || type == typeof(void))
                return "object";

            var arguments = type.GetGenericArguments();
            var names = (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName.Split('+');
            int consumed = 0;
            for (int index = 0; index < names.Length; index++)
            {
                int arity = names[index].IndexOf('`');
                string name = arity < 0 ? names[index] : names[index].Substring(0, arity);
                int count = arity < 0 ? 0 : int.Parse(names[index].Substring(arity + 1), System.Globalization.CultureInfo.InvariantCulture);
                names[index] = string.Join(".", name.Split('.').Select(Escape));
                if (count > 0)
                    names[index] += "<" + string.Join(", ", arguments.Skip(consumed).Take(count).Select(TypeName)) + ">";
                consumed += count;
            }
            return "global::" + string.Join(".", names);
        }
    }
}
