using System;
using System.Collections.Generic;

namespace WeChatSnip.Tests;

/// <summary>
/// 极简测试运行器：不引 xunit/NUnit，避免离线环境还原不了包。
/// 一个用例失败不影响后面的用例，最后按失败数返回退出码。
/// </summary>
public sealed class TestRunner
{
    private readonly List<string> _failures = new();
    private int _passed;
    private int _skipped;

    public void Test(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"  PASS  {name}");
        }
        catch (SkipTestException ex)
        {
            _skipped++;
            Console.WriteLine($"  SKIP  {name}  ({ex.Message})");
        }
        catch (Exception ex)
        {
            _failures.Add(name + Environment.NewLine + "        " + ex.Message);
            Console.WriteLine($"  FAIL  {name}");
            Console.WriteLine("        " + ex.Message);
        }
    }

    public void Section(string title)
    {
        Console.WriteLine();
        Console.WriteLine(title);
    }

    public int Summarize()
    {
        Console.WriteLine();
        Console.WriteLine(new string('-', 60));
        Console.WriteLine($"通过 {_passed} · 跳过 {_skipped} · 失败 {_failures.Count}");

        if (_failures.Count == 0) return 0;

        Console.WriteLine();
        Console.WriteLine("失败用例：");
        foreach (var failure in _failures)
        {
            Console.WriteLine("  - " + failure);
        }

        return 1;
    }
}

/// <summary>用"跳过"表达依赖环境（如系统没装 OCR 语言包）的用例。</summary>
public sealed class SkipTestException : Exception
{
    public SkipTestException(string reason) : base(reason)
    {
    }
}

public static class Assert
{
    public static void True(bool condition, string message = "期望为 true")
    {
        if (!condition) throw new Exception(message);
    }

    public static void False(bool condition, string message = "期望为 false")
    {
        if (condition) throw new Exception(message);
    }

    public static void Equal<T>(T expected, T actual, string message = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new Exception($"期望 {expected}，实际 {actual}。{message}");
        }
    }

    public static void InRange(int value, int min, int max, string message = "")
    {
        if (value < min || value > max)
        {
            throw new Exception($"期望落在 [{min}, {max}]，实际 {value}。{message}");
        }
    }

    public static TException Throws<TException>(Action action, string message = "") where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new Exception($"期望 {typeof(TException).Name}，实际 {ex.GetType().Name}。{message}");
        }

        throw new Exception($"期望抛出 {typeof(TException).Name}，但没有异常。{message}");
    }
}
