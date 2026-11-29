using System;
using System.Collections.Generic;

namespace ArtCapture
{
    sealed class LaunchRequest
    {
        public bool Simulate;
        public bool CardsSpecified;
        public int Cards;
        public string ReportPath;
        public string ScreenshotPath;
        public bool CloseAfterReport;
        public bool ReproEarlyRestart;
        public int SimStepMs;
        public int SimLastMs;
        public int SimHoldRound;
        public string SimShape = "";
        public int InitialPoints;
        public int InitialPreTrigger;
        public List<string> SimFaults = new List<string>();
#if SELF_TEST
        public string SdkSelfTestPath;
#endif
        public string Error;

        public static LaunchRequest Parse(string[] args)
        {
            LaunchRequest request = new LaunchRequest();
            for (int i = 0; i < args.Length; i++)
            {
                string inline;
                string arg = args[i];
                if (IsOption(arg, "--simulate", out inline))
                {
                    if (inline != null)
                    {
                        request.Error = "参数 --simulate 不接受取值。";
                        return request;
                    }
                    request.Simulate = true;
                }
                else if (IsOption(arg, "--cards", out inline))
                {
                    string raw = inline;
                    if (raw == null)
                    {
                        if (i + 1 >= args.Length)
                        {
                            request.Error = "参数 --cards 缺少数量。模拟只接受 4 或 5。";
                            return request;
                        }
                        raw = args[++i];
                    }
                    int count;
                    if (!int.TryParse(raw, out count))
                    {
                        request.Error = "参数 --cards 的数量无法识别。模拟只接受 4 或 5。";
                        return request;
                    }
                    request.CardsSpecified = true;
                    request.Cards = count;
                }
                else if (IsOption(arg, "--shell-report", out inline))
                {
                    string path = ReadValue(args, ref i, inline, "--shell-report", request);
                    if (request.Error != null)
                    {
                        return request;
                    }
                    request.ReportPath = path;
                }
                else if (IsOption(arg, "--screenshot", out inline))
                {
                    string path = ReadValue(args, ref i, inline, "--screenshot", request);
                    if (request.Error != null)
                    {
                        return request;
                    }
                    request.ScreenshotPath = path;
                }
                else if (IsOption(arg, "--close-after-report", out inline))
                {
                    if (inline != null)
                    {
                        request.Error = "参数 --close-after-report 不接受取值。";
                        return request;
                    }
                    request.CloseAfterReport = true;
                }
                else if (IsOption(arg, "--repro-early-restart", out inline))
                {
                    if (inline != null)
                    {
                        request.Error = "参数 --repro-early-restart 不接受取值。";
                        return request;
                    }
                    request.ReproEarlyRestart = true;
                }
                else if (IsOption(arg, "--sim-step-ms", out inline))
                {
                    int step;
                    if (!TryOptionInt(args, ref i, inline, "--sim-step-ms", request, out step) || step <= 0)
                    {
                        if (request.Error == null)
                        {
                            request.Error = "参数 --sim-step-ms 必须是正整数。";
                        }
                        return request;
                    }
                    request.SimStepMs = step;
                }
                else if (IsOption(arg, "--sim-last-ms", out inline))
                {
                    int last;
                    if (!TryOptionInt(args, ref i, inline, "--sim-last-ms", request, out last) || last <= 0)
                    {
                        if (request.Error == null)
                        {
                            request.Error = "参数 --sim-last-ms 必须是正整数。";
                        }
                        return request;
                    }
                    request.SimLastMs = last;
                }
                else if (IsOption(arg, "--initial-n", out inline))
                {
                    int points;
                    if (!TryOptionInt(args, ref i, inline, "--initial-n", request, out points) || points <= 0)
                    {
                        if (request.Error == null)
                        {
                            request.Error = "参数 --initial-n 必须是正整数。";
                        }
                        return request;
                    }
                    request.InitialPoints = points;
                }
                else if (IsOption(arg, "--initial-p", out inline))
                {
                    int pre;
                    if (!TryOptionInt(args, ref i, inline, "--initial-p", request, out pre) || pre < 0)
                    {
                        if (request.Error == null)
                        {
                            request.Error = "参数 --initial-p 不能为负。";
                        }
                        return request;
                    }
                    request.InitialPreTrigger = pre;
                }
                else if (IsOption(arg, "--sim-hold-round", out inline))
                {
                    int hold;
                    if (!TryOptionInt(args, ref i, inline, "--sim-hold-round", request, out hold) || hold <= 0)
                    {
                        if (request.Error == null)
                        {
                            request.Error = "参数 --sim-hold-round 必须是正整数。";
                        }
                        return request;
                    }
                    request.SimHoldRound = hold;
                }
                else if (IsOption(arg, "--sim-shape", out inline))
                {
                    string shape = ReadValue(args, ref i, inline, "--sim-shape", request);
                    if (request.Error != null)
                    {
                        return request;
                    }
                    shape = shape.Trim().ToLowerInvariant();
                    if (shape != "flat" && shape != "zero")
                    {
                        request.Error = "参数 --sim-shape 只接受 flat 或 zero。";
                        return request;
                    }
                    request.SimShape = shape;
                }
#if SELF_TEST
                else if (IsOption(arg, "--sdk-selftest", out inline))
                {
                    string path = ReadValue(args, ref i, inline, "--sdk-selftest", request);
                    if (request.Error != null)
                    {
                        return request;
                    }
                    request.SdkSelfTestPath = path;
                }
#endif
                else if (IsOption(arg, "--sim-fault", out inline))
                {
                    string fault = ReadValue(args, ref i, inline, "--sim-fault", request);
                    if (request.Error != null)
                    {
                        return request;
                    }
                    request.SimFaults.Add(fault);
                }
                else
                {
                    request.Error = "无法识别的参数“" + arg + "”。正常入口不带参数；模拟入口使用 --simulate --cards 4 或 --simulate --cards 5。";
                    return request;
                }
            }

            if (request.Simulate && !request.CardsSpecified)
            {
                request.Error = "模拟入口必须同时写出 --cards 4 或 --cards 5。";
                return request;
            }
            if (!request.Simulate && request.CardsSpecified)
            {
                request.Error = "指定 --cards 时必须同时给出 --simulate。正常入口不加载模拟卡。";
                return request;
            }
            if (request.Simulate && request.Cards != 4 && request.Cards != 5)
            {
                request.Error = "--cards 只接受 4 或 5。";
                return request;
            }
            if (!request.Simulate && (request.SimStepMs > 0 || request.SimLastMs > 0 || request.SimHoldRound > 0 || request.SimShape.Length > 0 || request.InitialPoints > 0 || request.ReproEarlyRestart || request.SimFaults.Count > 0))
            {
                request.Error = "模拟时序参数只能和 --simulate 一起使用。";
                return request;
            }
            return request;
        }

        static bool TryOptionInt(string[] args, ref int index, string inline, string name, LaunchRequest request, out int value)
        {
            value = 0;
            string raw = ReadValue(args, ref index, inline, name, request);
            if (request.Error != null)
            {
                return false;
            }
            return int.TryParse(raw, out value);
        }

        static string ReadValue(string[] args, ref int index, string inline, string name, LaunchRequest request)
        {
            string raw = inline;
            if (raw == null)
            {
                if (index + 1 >= args.Length)
                {
                    request.Error = "参数 " + name + " 缺少路径。";
                    return null;
                }
                raw = args[++index];
            }
            if (string.IsNullOrWhiteSpace(raw))
            {
                request.Error = "参数 " + name + " 缺少路径。";
                return null;
            }
            return raw;
        }

        static bool IsOption(string arg, string name, out string inline)
        {
            inline = null;
            if (string.Equals(arg, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            string prefix = name + "=";
            if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                inline = arg.Substring(prefix.Length);
                return true;
            }
            return false;
        }
    }
}
