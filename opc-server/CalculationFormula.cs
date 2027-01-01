using System;
using System.Globalization;

namespace ModbusOpcServer;

// Bind tag references once. No scripts or reflection run on the polling thread.
internal sealed class CalculationFormula
{
    private readonly string text;
    private readonly Func<string,Func<double>> bind;
    private int pos;
    private int depth;
    private bool hasInput;

    private CalculationFormula(string text,Func<string,Func<double>> bind)
    {
        this.text=text;
        this.bind=bind;
    }

    internal static Func<double> Parse(string expression,Func<string,Func<double>> bind)
    {
        if (expression.Length>1024) throw new FormatException(UiLanguage.T("Максимум 1024 символа.","Maximum 1024 characters."));
        var parser=new CalculationFormula(expression,bind);
        var result=parser.Sum();
        if (parser.pos!=expression.Length) throw parser.Error();
        if (!parser.hasInput) throw new FormatException(UiLanguage.T("Добавьте тег или A/B.","Include a tag or A/B."));
        return result;
    }

    private FormatException Error() => new(UiLanguage.T($"Ошибка в формуле, позиция {pos+1}.",$"Invalid formula at position {pos+1}."));
    private bool Take(char c)
    {
        while (pos<text.Length && char.IsWhiteSpace(text[pos])) pos++;
        if (pos==text.Length || text[pos]!=c) return false;
        pos++;
        return true;
    }
    private static double Check(double n) => TagProcessing.Finite(n) ? n : double.NaN;
    private Func<double> Sum()
    {
        var left=Product();
        while (Take('+') || Take('-'))
        {
            var add=text[pos-1]=='+';
            var a=left;
            var b=Product();
            left=()=>Check(add ? a()+b() : a()-b());
        }
        return left;
    }
    private Func<double> Product()
    {
        var left=Atom();
        while (Take('*') || Take('/'))
        {
            var multiply=text[pos-1]=='*';
            var a=left;
            var b=Atom();
            left=()=>Check(multiply ? a()*b() : a()/b());
        }
        return left;
    }
    private Func<double> Atom()
    {
        if (++depth>32) throw Error();
        try
        {
            if (Take('-')) { var x=Atom(); return ()=>-x(); }
            if (Take('+')) return Atom();
            if (Take('('))
            {
                var x=Sum();
                if (!Take(')')) throw Error();
                return x;
            }
            if (Take('['))
            {
                int end=text.IndexOf(']',pos);
                if (end<=pos) throw Error();
                var key=text.Substring(pos,end-pos);
                pos=end+1;
                hasInput=true;
                return bind(key);
            }
            int start=pos;
            while (pos<text.Length && (char.IsDigit(text[pos]) || text[pos]=='.')) pos++;
            if (pos>start)
            {
                if (!double.TryParse(text.Substring(start,pos-start),NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,out var number) || !TagProcessing.Finite(number)) throw Error();
                return ()=>number;
            }
            while (pos<text.Length && char.IsLetter(text[pos])) pos++;
            var name=text.Substring(start,pos-start).ToUpperInvariant();
            if (name=="A" || name=="B") { hasInput=true; return bind(name); }
            if (!Take('(')) throw Error();
            var first=Sum();
            var second=Take(',') ? Sum() : null;
            if (!Take(')')) throw Error();
            if (second==null) return name switch {
                "ABS"=>()=>Math.Abs(first()), "SQRT"=>()=>Math.Sqrt(first()),
                "ROUND"=>()=>Math.Round(first()), _=>throw Error()
            };
            return name switch {
                "MIN"=>()=>Math.Min(first(),second()), "MAX"=>()=>Math.Max(first(),second()),
                "POW"=>()=>Power(first(),second()), _=>throw Error()
            };
        }
        finally { depth--; }
    }
    private static double Power(double x,double y) =>
        TagProcessing.Finite(x) && TagProcessing.Finite(y) ? Check(Math.Pow(x,y)) : double.NaN;
}
