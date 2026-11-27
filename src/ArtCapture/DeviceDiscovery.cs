using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ArtCapture
{
    static class DeviceDiscovery
    {
        internal sealed class Card
        {
            public string Resource, Model, Error;
            public bool Opened, StopRetry, FromStation, Expected;
            public uint Driver, Firmware, Library;
            public bool Ready { get { return Error == null; } }
        }

        internal sealed class Result
        {
            public List<Card> Cards = new List<Card>();
            public ProbeResult Inventory;
            public string Refresh, Report;
            public string[] RefreshTargets = new string[0];
            public int Passes;
        }

        internal static Card Check(IArtScope scope, string resource, ProbeResult inventory, string model, AcquisitionTrace log)
        {
            var card = new Card { Resource = resource, Model = model };
            if (scope == null || !scope.LibraryLoaded) { card.Error = "SDK 未加载"; card.StopRetry = true; return card; }
            IntPtr handle;
            int init = scope.Init(resource, out handle);
            card.Opened = init >= 0 && handle != IntPtr.Zero;
            if (!card.Opened)
            {
                card.StopRetry = init == -200481 || init == -200219;
                card.Error = init == -200481 ? "设备已被占用" : "资源打不开";
                card.Error += "（init=" + init + "）";
                log.Line(resource + " init=" + init + " handleReturned=" + (handle != IntPtr.Zero) + " " + card.Error);
                return card;
            }
            int close = scope.Close(handle);
            log.Line(resource + " init=" + init + " handleReturned=True close=" + close);
            if (close < 0)
            {
                card.StopRetry = true;
                card.Error = "资源关闭失败（close=" + close + "）";
                return card;
            }
            bool read = scope.TryReadEep(resource, out card.Library, out card.Driver, out card.Firmware);
            log.Line(resource + " EEP=" + read + " Library=" + (card.Library == uint.MaxValue ? "N/A" : card.Library.ToString()) + " Driver=" + card.Driver + " Firmware=" + card.Firmware);
            // Confirmed field hardware reports a populated Library=0 alongside valid driver and firmware.
            if (!read || card.Driver == 0 || card.Driver == uint.MaxValue ||
                card.Firmware == 0 || card.Firmware == uint.MaxValue)
            {
                card.Error = "EEP 驱动或固件版本未就绪";
                return card;
            }
            if (card.Model == null)
            {
                card.Model = StationProfile.Match(inventory, resource, card.Driver, card.Firmware);
                card.FromStation = card.Model != null;
            }
            return card;
        }

        internal static Result Scan(IArtScope scope, string requested, string[] existing, Func<ProbeResult> inventory,
            Func<Action<string>,Dictionary<string, string>> readModels, Func<string[], string> refresh)
        {
            var result = new Result();
            var comparer = StringComparer.OrdinalIgnoreCase;
            var named = new HashSet<string>(existing, comparer);
            if (requested != null)
                foreach (string name in requested.Split(',')) if (name.Trim().Length > 0) named.Add(name.Trim());
            var blocked = new Dictionary<string,Card>(comparer);
            var observed = new HashSet<string>(comparer);
            using (var log = AcquisitionTrace.OpenReport("discovery", scope as NativeArtScope))
            {
                result.Report = log.Location;
                for (int pass = 1; pass <= 4; pass++)
                {
                    if (pass > 1) Thread.Sleep(pass == 4 ? 1200 : 450);
                    result.Passes = pass;
                    result.Inventory = inventory();
                    var models = readModels(log.Line);
                    int present = result.Inventory.Present8586Ids.Count;
                    log.Line("pass=" + pass + " PnP=" + present + " DMC=" + string.Join(",",models.Keys) + " " + result.Inventory.Notes);
                    var candidates = DmcResources.Candidates(requested, models);
                    foreach (string resource in existing.Concat(observed)) if (!candidates.Contains(resource, comparer)) candidates.Add(resource);
                    var checks = new List<Card>();
                    foreach (string resource in candidates)
                    {
                        Card card;
                        if (!blocked.TryGetValue(resource,out card))
                        {
                            string model;
                            models.TryGetValue(resource,out model);
                            try { card = Check(scope,resource,result.Inventory,model,log); }
                            catch (Exception ex)
                            {
                                card = new Card { Resource = resource, Error = "SDK 核对中断：" + ex.Message, StopRetry = true };
                                log.Line(resource + " " + card.Error);
                            }
                            if (card.StopRetry) blocked.Add(resource,card);
                        }
                        if (card.Opened || models.ContainsKey(resource)) observed.Add(resource);
                        checks.Add(card);
                    }
                    int accounted = checks.Count(c => c.Opened || c.StopRetry);
                    bool unaccounted = string.IsNullOrWhiteSpace(requested) && accounted < present;
                    foreach (var card in checks)
                        card.Expected = card.StopRetry || named.Contains(card.Resource) || observed.Contains(card.Resource) || unaccounted;
                    result.Cards = checks;
                    var pending = checks.Where(c => !c.Ready && c.Expected && !c.StopRetry).ToList();
                    if (pending.Count == 0)
                    {
                        if (pass == 1 && ((accounted == 0 && present == 0) ||
                            (string.IsNullOrWhiteSpace(requested) && present < accounted && checks.Any(c => c.Ready && c.Model == null)))) continue;
                        break;
                    }
                    if (pass == 2 || pass == 3)
                    {
                        // A name given by the operator alone does not establish that a board is present.
                        if (blocked.Count > 0)
                        {
                            result.Refresh = "检测到设备占用或释放失败，跳过 ArtDMC 刷新。";
                            log.Line(result.Refresh);
                            break;
                        }
                        var targets = pending.Where(c => observed.Contains(c.Resource) || existing.Contains(c.Resource, comparer))
                            .Select(c => c.Resource).ToArray();
                        if (pass == 2 && targets.Length == 0 && unaccounted)
                            targets = pending.Select(c => c.Resource).ToArray();
                        if (pass == 3)
                        {
                            // Opening DMC may expose a configured alias for the first time.
                            targets = targets.Where(n => models.ContainsKey(n) && !result.RefreshTargets.Contains(n,comparer)).ToArray();
                            if (targets.Length == 0) continue;
                        }
                        if (targets.Length == 0) break;
                        targets = targets.Take(5).ToArray();
                        result.RefreshTargets = targets;
                        try { result.Refresh = refresh(targets); }
                        catch (Exception ex) { result.Refresh = "ArtDMC 刷新未完成：" + ex.Message; }
                        log.Line("ArtDMC " + string.Join(",", targets) + " " + result.Refresh);
                    }
                }
                foreach (var card in result.Cards)
                    log.Line("result " + card.Resource + " " + (card.Ready ? "就绪 " + (card.Model ?? "型号待核对") : card.Error));
                log.Line("passes=" + result.Passes + "；" + (result.Refresh ?? "未调用 ArtDMC 刷新"));
            }
            return result;
        }
    }
}
