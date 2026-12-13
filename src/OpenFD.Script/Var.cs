namespace OpenFD.Script;

public sealed record Var(int Line, string Name) : Expr(Line);
