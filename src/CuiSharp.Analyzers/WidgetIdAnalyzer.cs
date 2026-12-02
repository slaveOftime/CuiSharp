using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace CuiSharp.Analyzers;

/// <summary>
/// The id rule: a widget id keys its hover, focus, scroll and text state, so a constant id
/// inside a loop makes every row share one state.
/// </summary>
/// <remarks>
/// Only literal ids are reported. An id built from a loop index, or a call the compiler
/// cannot fold, is almost always unique already, and a rule that guesses would be noise.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WidgetIdAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Diagnostics.ConstantIdInLoop];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);

        context.RegisterCompilationStartAction(start =>
        {
            KnownTypes types = new(start.Compilation);
            start.RegisterSyntaxNodeAction(ctx => Check(ctx, types), SyntaxKind.InvocationExpression);
        });
    }

    private static void Check(SyntaxNodeAnalysisContext context, KnownTypes types)
    {
        InvocationExpressionSyntax invocation = (InvocationExpressionSyntax)context.Node;
        if (!SyntaxHelpers.InLoop(invocation))
        {
            return;
        }

        if (invocation.ArgumentList.Arguments.Count == 0)
        {
            return;
        }

        // Inside an id scope or a Keyed loop the literal is already namespaced; that is the
        // documented fix, so do not report it again.
        if (InsideIdScope(invocation))
        {
            return;
        }

        if (context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol is not IMethodSymbol method || !types.IsUiMethod(method, invocation, context.SemanticModel, context.CancellationToken))
        {
            return;
        }

        if (method.Parameters.Length == 0 || method.Parameters[0].Type.SpecialType != SpecialType.None)
        {
            return;
        }

        if (method.Parameters[0].Type.ToDisplayString() != "CuiSharp.UiText")
        {
            return;
        }

        // UiText is also used for display text and for addressing state owned elsewhere.
        // Neither registers per-row state keyed by this argument.
        if (NonRowIdMethods.Contains(method.Name))
        {
            return;
        }

        ExpressionSyntax first = invocation.ArgumentList.Arguments[0].Expression;
        if (first is not LiteralExpressionSyntax literal || literal.Token.ValueText.Length == 0)
        {
            return;
        }

        // A label-and-id pair (ui.Tree("node", ...)) is still a constant id.
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.ConstantIdInLoop, literal.GetLocation(), literal.Token.ValueText));
    }

    // Reviewed against native implementations, not just UiText's signature. In particular,
    // Gauge, Meter and ProgressRing animate by their label and must NOT be excluded as display.
    private static readonly HashSet<string> NonRowIdMethods = new(StringComparer.Ordinal)
    {
        // Plain text/drawing has no label-keyed state (nowrap Text salts its id with node_count).
        "Text", "Heading", "Label", "Secondary", "Muted", "Code", "Kbd", "Badge", "Avatar",
        "Icon", "DrawText", "DrawIcon", "MeasureText", "NavSection", "Metric", "TimelineItem",
        "MenuLabel", "ChatDivider", "TreeTableName",
        // Targets an existing widget, uses the last widget's id, or allocates an independent handle.
        "ScrollTo", "MakeId", "RectOf", "Tooltip", "Toast", "Id", "Automation",
        "PopoverOpen", "PopoverClose", "PopoverToggle", "PopoverIsOpen",
        "CodeEditorGoto", "CodeEditorSelect", "CodeEditorFind", "HexViewGoto", "SignatureClear",
        "DockSave", "DockLoad",
        // Pure helpers or resource loading, not a widget keyed by the string.
        "LoadFont", "EmojiFontLoadFile", "EmojiSupported", "DrawEmoji", "Emoji", "CronDescribe",
    };

    private static bool InsideIdScope(SyntaxNode node)
    {
        foreach (SyntaxNode ancestor in node.Ancestors())
        {
            if (ancestor is UsingStatementSyntax usingStatement)
            {
                if (IsIdCall(usingStatement.Expression))
                {
                    return true;
                }

                if (usingStatement.Declaration is { Variables.Count: > 0 } decl &&
                    IsIdCall(decl.Variables[0].Initializer?.Value))
                {
                    return true;
                }
            }

            if (ancestor is BlockSyntax block)
            {
                foreach (StatementSyntax statement in block.Statements)
                {
                    if (statement.SpanStart >= node.SpanStart)
                    {
                        break;
                    }

                    if (statement is LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0, Declaration.Variables: { Count: > 0 } vars } &&
                        IsIdCall(vars[0].Initializer?.Value))
                    {
                        return true;
                    }
                }
            }

            if (ancestor is ForEachStatementSyntax foreachStatement && IsIdCall(foreachStatement.Expression))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIdCall(ExpressionSyntax? expression) =>
        expression is InvocationExpressionSyntax
        {
            Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Id" or "Keyed" }
        };
}
