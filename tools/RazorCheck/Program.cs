using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Razor;
using System.Web.Razor.Generator;
using System.Web.Razor.Parser;

namespace Wsd.RazorCheck
{
    /// <summary>
    /// 用 ASP.NET 自带的 Razor 解析器把所有 .cshtml 过一遍，报告语法错误。
    /// 它不编译 C#（所以拼错属性名查不出来），但能挡住 @ 块不闭合、
    /// section 写错、标签不配对这类"打开页面才 500"的低级错误。
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            string root = args.Length > 0 ? args[0] : @"E:\wsd-wifiweb\Wsd.Web\Views";
            if (!Directory.Exists(root))
            {
                Console.WriteLine("目录不存在：" + root);
                return 2;
            }

            var files = Directory.GetFiles(root, "*.cshtml", SearchOption.AllDirectories).OrderBy(f => f).ToList();
            Console.WriteLine("检查 " + files.Count + " 个视图…");
            Console.WriteLine();

            int errors = 0;

            foreach (var file in files)
            {
                var host = new RazorEngineHost(new CSharpRazorCodeLanguage())
                {
                    DefaultClassName = "View_" + Path.GetFileNameWithoutExtension(file),
                    DefaultNamespace = "Wsd.Web.Views",
                    GeneratedClassContext = new GeneratedClassContext("Execute", "Write", "WriteLiteral", "WriteTo",
                        "WriteLiteralTo", "Template", "DefineSection")
                };

                var engine = new RazorTemplateEngine(host);

                try
                {
                    using (var reader = new StreamReader(file, System.Text.Encoding.UTF8))
                    {
                        var result = engine.GenerateCode(reader, host.DefaultClassName, host.DefaultNamespace, file);
                        var parserErrors = result.ParserErrors.ToList();

                        if (parserErrors.Count == 0)
                        {
                            Console.WriteLine("  [OK]   " + Path.GetFileName(file));
                        }
                        else
                        {
                            errors += parserErrors.Count;
                            Console.WriteLine("  [FAIL] " + Path.GetFileName(file));
                            foreach (var error in parserErrors)
                            {
                                Console.WriteLine("         " + error);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    errors++;
                    Console.WriteLine("  [FAIL] " + Path.GetFileName(file) + "  " + ex.Message);
                }
            }

            Console.WriteLine();
            Console.WriteLine(errors == 0 ? "全部视图语法通过。" : "共 " + errors + " 处语法问题。");
            return errors == 0 ? 0 : 1;
        }
    }
}
