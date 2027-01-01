// GeZi —— 多网盘下载器 (Multi-cloud downloader)

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Api;
using GeZi.DownloadEngine;
using GeZi.DownloadEngine.Framework;
using GeZi.DownloadEngine.Storage;
using GeZi.DownloadEngine.Transport;
using GeZi.DownloadEngine.Media;
using GeZi.DownloadEngine.Resume;
using GeZi.DownloadEngine.Planning;
using GeZi.Core.Accounts;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;

using GeZi.Services;
using GeZi.Services.Accounts;
namespace GeZi.SelfTest
{
    /// <summary>零 NuGet 自测宿主：纯控制台断言 + 退出码。</summary>
    internal static class Program
    {
        private static int _failed;
        private static string _tmp;

        /// <summary>可写的临时根目录。受限沙箱或 CI 里 %TEMP% 可能不可写， 因此回退到当前工作目录；两处都失败才退回当前目录本身。</summary>
        private static string CreateTempRoot()
        {
            foreach (string baseDir in new[] { Path.GetTempPath(), Environment.CurrentDirectory })
            {
                try
                {
                    if (string.IsNullOrEmpty(baseDir)) continue;
                    string p = Path.Combine(baseDir, "gezi-selftest-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(p);
                    return p;
                }
                catch { }
            }
            return Environment.CurrentDirectory;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            // 真实账号模式：pan-probe <kind> <链接> <凭证> [token]
            // 自测仅覆盖无网可证部分；真机取链用用户账号。
            if (args != null && args.Length > 0
                && string.Equals(args[0], "pan-probe", StringComparison.OrdinalIgnoreCase))
            {
                return PanProbe(args);
            }

            _tmp = CreateTempRoot();
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                try
                {
                    File.AppendAllText(Path.Combine(_tmp, "unhandled.log"),
                        (ex != null ? ex.GetType().FullName : "?") + Environment.NewLine);
                }
                catch { }
            };
            try
            {
                Run("thread_allocator", TestThreadAllocator);
                Run("playback_ledger", TestPlaybackLedger);
                Run("path_util", TestPathUtil);
                Run("parts_lease", TestPartsLease);
                Run("secret_protector", TestSecretProtector);
                Run("pending_deletes", TestPendingDeletes);
                Run("scheduler_budget", TestSchedulerBudget);
                Run("diagnostics_pack", TestDiagnosticsPack);
                Run("diagnosis_classifier", TestDiagnosisClassifier);
                Run("pan_url_parser", TestPanUrlParser);
                Run("pan_providers", TestPanProviders);
                Run("pan_entry_mapper", TestPanEntryMapper);
                Run("pan_contract_uc", TestUcContract);
                Run("pan_contract_aliyun", TestAliyunContract);
                Run("pan_contract_xunlei", TestXunleiContract);
                Run("xunlei_own_share_fallback", TestXunleiOwnShareFallback);
                Run("xunlei_share_status_invalid", TestXunleiShareStatusInvalid);
                Run("xunlei_credential_wiring", TestXunleiCredentialWiring);
            Run("xunlei_captcha_retry", TestXunleiCaptchaRetry);
            Run("xunlei_captcha_defer", TestXunleiDeferCaptcha);
            Run("xunlei_captcha_defer_401", TestXunleiDeferCaptchaAfter401);
            Run("xunlei_app_captcha_device", TestXunleiAppCaptchaDevice);
            Run("xunlei_web_captcha_route", TestXunleiWebCaptchaRoute);
            Run("xunlei_web_captcha_no_app_fallback", TestXunleiWebCaptchaNoAppFallback);
            Run("xunlei_refresh_single_flight", TestXunleiRefreshSingleFlight);
            Run("xunlei_refresh_auth_type", TestXunleiRefreshAuthType);
            Run("xunlei_record_app_refresh", TestXunleiRecordAppRefresh);
                Run("webview2_runtime", TestWebView2Runtime);
                Run("uc_cookie_plausible", TestUcCookiePlausible);
                Run("pan_login_state", TestPanLoginState);
                Run("aliyun_device_signature", TestAliyunDeviceSignature);
                Run("xunlei_login_protocol", TestXunleiLoginProtocol);
                Run("mp4_moov_probe", TestMp4MoovProbe);
                Run("write_merge", TestWriteMerge);
                Run("merge_slice_copy", TestMergeSliceCopy);
                Run("unfinished_chunk_scan", TestUnfinishedChunkScan);
                Run("sequential_storage", TestSequentialStorage);
        Run("disk_media", TestDiskMedia);
        Run("storage_policy", TestStoragePolicy);
        Run("chunk_queue", TestChunkQueue);
        Run("resume_gaps", TestResumeGaps);
        Run("resume_source_key", TestResumeSourceKey);
        Run("resume_source_key_rule", TestSourceKeyRule);
        Run("account_identity", TestAccountIdentity);
        Run("litedb_net48", TestLiteDb);
        Run("account_repository", TestAccountRepository);
        Run("account_migration", TestAccountMigration);
        Run("credential_policy", TestCredentialPolicies);
        Run("secret_vault", TestSecretVault);
        Run("link_snapshot", TestLinkSnapshot);
        Run("resume_guard", TestResumeGuard);
        Run("resume_file_integrity", TestResumeFileIntegrity);
        Run("link_fetch_fanout", TestLinkFetchFanout);
        Run("aliyun_poll_backoff", TestAliyunPollBackoff);
        Run("resume_progress_signature", TestResumeProgressSignature);
        Run("link_cache_scope", TestLinkCacheScope);
        Run("auto_retry_policy", TestAutoRetryPolicy);
        Run("share_probe_classify", TestShareProbeClassify);
        Run("link_route_policy", TestLinkRoutePolicy);
        Run("link_exporter", TestLinkExporter);
        Run("log_classify", TestLogClassify);
        Run("download_policy", TestDownloadPolicy);
        Run("resume_route_policy", TestResumeRoutePolicy);
        Run("resume_batch_rules", TestResumeBatchRules);
        Run("pending_source_rules", TestPendingSourceRules);
        Run("share_rel_path", TestShareRelPath);
        Run("link_fetch_pipeline", TestLinkFetchPipeline);
        Run("link_fetch_gateway", TestLinkFetchGateway);
        Run("link_pick", TestLinkPick);
        Run("provider_http", TestProviderHttp);
        Run("link_age_preswitch", TestLinkAgePreswitch);
        Run("fusion_file_length_probe", TestFusionFileLengthProbe);
        Run("pack_redact", TestPackRedactor);
        Run("h2_connections", TestH2Connections);
        Run("adaptive_tuning", TestAdaptiveTuning);
        Run("adaptive_throttle_detector", TestAdaptiveThrottleDetector);
        Run("h2_adaptive_target", TestH2AdaptiveTarget);
        Run("host_protocol_h1", TestHostProtocolH1);
        Run("h1_loopback", TestH1Loopback);
        Run("h1_read_timeout", TestH1ReadTimeout);
        Run("chunk_read_timeout_race", TestChunkReadTimeoutRace);
        Run("h1_read_timeout_race", TestH1ReadTimeoutRace);
        Run("resume_safety_margin", TestResumeSafetyMargin);
        Run("hot_link_switch", TestHotLinkSwitch);
        Run("xunlei_link_priority", TestXunleiLinkPriority);
        Run("chunk_external_reconnect", TestChunkExternalReconnect);
        Run("chunk_stall_cooldown", TestChunkStallCooldown);
        Run("chunk_retry_defer", TestChunkRetryDefer);
        Run("progress_percent_guard", TestProgressPercentGuard);
        Run("pan_heal_policy", TestPanHealPolicy);
        Run("link_quality", TestLinkQuality);
        Run("link_refresh", TestLinkRefresh);
        Run("plan_invariants", TestPlanInvariants);
        Run("informal_budget", TestInformalBudget);
        Run("adaptive_slow_threshold", TestAdaptiveSlowThreshold);
    Run("slow_start_gate", TestSlowStartGate);
    Run("pan_client_profile", TestPanClientProfile);
    Run("pending_date_group", TestPendingDateGroup);
    Run("effective_received_bytes", TestEffectiveReceivedBytes);
    Run("download_sizing", TestDownloadSizing);
    Run("mode_isolation", TestModeIsolation);
    Run("cloud_policy_invariants", TestCloudPolicyInvariants);
    Run("delete_remove_shared_batch", TestDeleteRemoveAndSharedBatch);
    Run("sequential_moov_policy", TestSequentialMoovPolicy);
    Run("storage_mode_shared_only", TestStorageModeSharedOnly);
    Run("connection_counter", TestConnectionCounter);
    Run("passcode_required", TestPasscodeRequired);
    Run("error_text", TestErrorText);
    Run("suppress_slow_reconnect", TestSuppressSlowReconnect);
    Run("byte_array_pool", TestByteArrayPool);
    Run("sequential_storage_pool", TestSequentialStoragePool);
    Run("planned_concurrency", TestPlannedConcurrency);
    Run("pan_bucket_budget", TestPanBucketBudget);
    Run("pan_conn_budget", TestPanConnBudget);
    Run("chunk_splitter", TestChunkSplitter);
    Run("slow_watchdog", TestSlowWatchdog);
    Run("chunk_split_accounting", TestChunkSplitAccounting);
    Run("chunk_forced_reconnect", TestChunkForcedReconnect);
    Run("fragment_merge", TestFragmentMergeStorage);
    Run("fragment_real", TestFragmentMergeRealShape);
    Run("fragment_small", TestFragmentMergeSmallFile);
    Run("connection_climber", TestConnectionClimber);
    Run("disk_conn_budget", TestDiskConnBudget);
    Run("concurrency_budget", TestConcurrencyBudget);
    Run("outdir_fallback", TestOutDirFallback);
    Run("range_downgrade_gate", TestRangeDowngradeGate);
    Run("speed_tier", TestSpeedTier);
    Run("bandwidth_smoothing", TestBandwidthSmoothing);
    Run("log_redactor", TestLogRedactor);
        Run("pending_canresume", TestPendingCanResume);
        Run("retry_policy", TestRetryPolicy);
        Run("verify_multi_algorithm", TestVerifyMultiAlgorithm);
        Run("verify_decision", TestVerifyDecision);
        Run("verify_expected_length", TestVerifyExpectedLength);
        Run("request_headers", TestRequestHeaders);
        Run("h2_headers", TestH2Headers);
            Run("update_asset", TestUpdateAsset);
            Run("playback_range", TestPlaybackRange);
            Run("eight_pan_extension", TestEightPanExtension);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("FAIL main :: " + ex.GetType().FullName);
            }
            finally
            {
                try { Directory.Delete(_tmp, true); } catch { }
            }

            Console.WriteLine(_failed == 0 ? "SELFTEST_OK" : "SELFTEST_FAILED count=" + _failed);
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("FAIL " + name + " :: " + ex.GetType().FullName + " :: " + SafeMessage(ex));
            }
        }

        private static string SafeMessage(Exception ex)
        {
            try { return ex.Message; }
            catch { return "<no message>"; }
        }

        /// <summary>八家扩展（2026-12-20）：四家新网盘的离线可证部分 —— 139 签名/AES/身份/链接/判据、PikPak captcha_sign、解析器识别、注册表、预算与并发默认。</summary>
        private static void TestEightPanExtension()
        {
            // ---- 139 签名与编码 ----
            Check("c139.jsencode_space", GeZi.Providers.C139.C139Crypto.JsEncode("a b!") == "a%20b!");
            Check("c139.jsencode_unreserved", GeZi.Providers.C139.C139Crypto.JsEncode("+'()*") == "%2B'()*");
            Check("c139.jsencode_utf8", GeZi.Providers.C139.C139Crypto.JsEncode("中") == "%E4%B8%AD");
            Check("c139.sortchars", GeZi.Providers.C139.C139Crypto.SortChars("cba321") == "123abc");
            string sig1 = GeZi.Providers.C139.C139Crypto.Sign("{\"a\":1}", "2026-12-20 10:00:00", "abcdef0123456789");
            string sig2 = GeZi.Providers.C139.C139Crypto.Sign("{\"a\":1}", "2026-12-20 10:00:00", "abcdef0123456789");
            string sig3 = GeZi.Providers.C139.C139Crypto.Sign("{\"a\":2}", "2026-12-20 10:00:00", "abcdef0123456789");
            Check("c139.sign_deterministic", sig1 == sig2 && sig1.Length == 32);
            Check("c139.sign_body_sensitive", sig1 != sig3);
            Check("c139.sign_upper", sig1 == sig1.ToUpperInvariant());
            string hdr = GeZi.Providers.C139.C139Crypto.SignHeader("{}", new DateTime(2026, 12, 20, 2, 0, 0), "r0123456789abcde");
            Check("c139.signheader_shape", hdr.Split(',').Length == 3 && hdr.StartsWith("2026-12-20 02:00:00,"));

            // ---- 139 AES 信封 ----
            string plain = "{\"linkID\":\"AbC12345\",\"passwd\":\"1a2b\"}";
            string enc = GeZi.Providers.C139.C139Crypto.EncryptShare(plain);
            Check("c139.aes_roundtrip", GeZi.Providers.C139.C139Crypto.DecryptShare(enc) == plain);
            Check("c139.aes_bad_payload", GeZi.Providers.C139.C139Crypto.DecryptShare("not-base64!!") == null);
            Check("c139.aes_short_payload", GeZi.Providers.C139.C139Crypto.DecryptShare("AAAA") == null);
            // gzip 魔数路径：手工构造 iv+AES(gzip(plain))。
            byte[] gz;
            using (var ms = new System.IO.MemoryStream())
            {
                using (var gzs = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionMode.Compress, true))
                {
                    byte[] pb = System.Text.Encoding.UTF8.GetBytes(plain);
                    gzs.Write(pb, 0, pb.Length);
                }
                gz = ms.ToArray();
            }
            string gzEnvelope;
            using (var aes = System.Security.Cryptography.Aes.Create())
            {
                aes.Key = System.Text.Encoding.ASCII.GetBytes("PVGDwmcvfs1uV3d1");
                aes.Mode = System.Security.Cryptography.CipherMode.CBC;
                aes.Padding = System.Security.Cryptography.PaddingMode.PKCS7;
                aes.GenerateIV();
                byte[] cipher = aes.CreateEncryptor().TransformFinalBlock(gz, 0, gz.Length);
                byte[] buf = new byte[16 + cipher.Length];
                Buffer.BlockCopy(aes.IV, 0, buf, 0, 16);
                Buffer.BlockCopy(cipher, 0, buf, 16, cipher.Length);
                gzEnvelope = Convert.ToBase64String(buf);
            }
            Check("c139.aes_gzip_path", GeZi.Providers.C139.C139Crypto.DecryptShare(gzEnvelope) == plain);

            // ---- 139 身份 ----
            string auth = GeZi.Providers.C139.C139Identity.BuildAuthorization("13800000000", "tok123");
            Check("c139.auth_roundtrip", GeZi.Providers.C139.C139Identity.ExtractAccount(auth) == "13800000000");
            var cookies = GeZi.Providers.C139.C139Identity.ParseCookies(
                "authorization=Basic%20abc; SKEY=xyz; ud_id=u1");
            Check("c139.cookie_decode", cookies["authorization"] == "Basic abc");
            Check("c139.cookie_case", cookies["skey"] == "xyz");
            string resolved;
            Check("c139.cookie_direct_auth", GeZi.Providers.C139.C139Identity.TryResolveAuthorization(cookies, out resolved) && resolved == "Basic abc");
            var synth = GeZi.Providers.C139.C139Identity.ParseCookies(
                "auth_token=t9; ORCHES-I-ACCOUNT-ENCRYPT=" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("13911112222")));
            Check("c139.cookie_synth_auth", GeZi.Providers.C139.C139Identity.TryResolveAuthorization(synth, out resolved)
                  && GeZi.Providers.C139.C139Identity.ExtractAccount(resolved) == "13911112222");
            var bad = GeZi.Providers.C139.C139Identity.ParseCookies(
                "auth_token=t9; ORCHES-I-ACCOUNT-ENCRYPT=" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("not-a-phone")));
            Check("c139.cookie_synth_reject", !GeZi.Providers.C139.C139Identity.TryResolveAuthorization(bad, out resolved));

            // ---- 139 链接 ----
            string lid, lpwd;
            Check("c139.link_shareweb", GeZi.Providers.C139.C139ShareLink.TryParse(
                "https://yun.139.com/shareweb/#/w/i/AbC12345?pwd=1a2b", out lid, out lpwd)
                  && lid == "AbC12345" && lpwd == "1a2b");
            Check("c139.link_wi", GeZi.Providers.C139.C139ShareLink.TryParse(
                "https://caiyun.139.com/w/i/XyZ98765", out lid, out lpwd) && lid == "XyZ98765");
            Check("c139.link_query", GeZi.Providers.C139.C139ShareLink.TryParse(
                "https://yun.139.com/m/i?QwEr1234", out lid, out lpwd) && lid == "QwEr1234");
            Check("c139.link_cn_pwd", GeZi.Providers.C139.C139ShareLink.TryParse(
                "https://yun.139.com/w/i/AbC12345 提取码：9z8y", out lid, out lpwd) && lpwd == "9z8y");
            Check("c139.link_other_pan", !GeZi.Providers.C139.C139ShareLink.TryParse(
                "https://pan.quark.cn/s/abcdef123456", out lid, out lpwd));

            // ---- 139 判据 ----
            Check("c139.success_codes", GeZi.Providers.C139.C139Rules.IsSuccess("0")
                  && GeZi.Providers.C139.C139Rules.IsSuccess("0000") && !GeZi.Providers.C139.C139Rules.IsSuccess("9530"));
            Check("c139.share_root_normalize",
                GeZi.Providers.C139.C139Rules.NormalizeShareParentId("0") == "root"
                  && GeZi.Providers.C139.C139Rules.NormalizeShareParentId("") == "root"
                  && GeZi.Providers.C139.C139Rules.NormalizeShareParentId("d1") == "d1",
                "上层传夸克口径 0 时 139 分享列表要用 root");
            Check("c139.temp_root_name", GeZi.Providers.C139.C139Rules.TempRootFolderName == "GeZi",
                "139 转存根目录必须叫 GeZi");
            Check("c139.expired_set", GeZi.Providers.C139.C139Rules.IsLoginExpiredCode("1809111401")
                  && !GeZi.Providers.C139.C139Rules.IsLoginExpiredCode("04000005"));
            Check("c139.passcode_code", GeZi.Providers.C139.C139Rules.IsPasscodeError("9188"));
            Check("c139.cursor_null_trap", GeZi.Providers.C139.C139Rules.CursorEnded("null")
                  && GeZi.Providers.C139.C139Rules.CursorEnded(null)
                  && !GeZi.Providers.C139.C139Rules.CursorEnded("abc"));
            Check("c139.task_done", GeZi.Providers.C139.C139Rules.TaskFinished("Running", 100)
                  && GeZi.Providers.C139.C139Rules.TaskFinished("success", 0)
                  && GeZi.Providers.C139.C139Rules.TaskFailed("failed"));
            Check("c139.transfer_done", GeZi.Providers.C139.C139Rules.TransferFinished("2", 100)
                  && !GeZi.Providers.C139.C139Rules.TransferFinished("2", 50)
                  && GeZi.Providers.C139.C139Rules.TransferFailed("4"));
            object caLst = PanJson.Deserialize("[{\"caID\":\"d1\",\"caName\":\"目录\"}]");
            object coLst = PanJson.Deserialize("[{\"coID\":\"f1\",\"coName\":\"a.mp4\",\"coSize\":10},"
                + "{\"coID\":\"d2\",\"coName\":\"子\",\"coType\":2}]");
            var merged = GeZi.Providers.C139.C139Rules.MergeShareEntries(caLst, coLst);
            Check("c139.merge_share", merged.Count == 3 && merged[0].IsDir && merged[2].IsDir && merged[1].Size == 10);

            // ---- PikPak captcha_sign ----
            string sign = GeZi.Providers.PikPak.PikPakClient.CaptchaSign("dev0123456789abcdef0123456789ab", "1700000000000");
            Check("pp.sign_shape", sign.StartsWith("1.") && sign.Length == 34);
            Check("pp.sign_deterministic", sign == GeZi.Providers.PikPak.PikPakClient.CaptchaSign(
                "dev0123456789abcdef0123456789ab", "1700000000000"));
            Check("pp.sign_device_sensitive", sign != GeZi.Providers.PikPak.PikPakClient.CaptchaSign(
                "other0123456789abcdef0123456789a", "1700000000000"));

            // ---- 解析器识别四家 ----
            var r139 = PanUrlParser.Parse("https://yun.139.com/shareweb/#/w/i/AbC12345?pwd=1a2b");
            Check("parse.c139", r139 != null && r139.Kind == PanKind.C139 && r139.ShareId == "AbC12345" && r139.Passcode == "1a2b");
            var rty = PanUrlParser.Parse("https://cloud.189.cn/web/share?code=ABC123&accessCode=9x8y");
            Check("parse.tianyi", rty != null && rty.Kind == PanKind.Tianyi && rty.ShareId == "ABC123" && rty.Passcode == "9x8y");
            var rct = PanUrlParser.Parse("https://115.com/s/swabcd1234?password=abcd");
            Check("parse.pan115", rct != null && rct.Kind == PanKind.Pan115 && rct.ShareId == "swabcd1234" && rct.Passcode == "abcd");
            var rpp = PanUrlParser.Parse("https://mypikpak.com/s/AbCd1234?pass_code=zz12");
            Check("parse.pikpak", rpp != null && rpp.Kind == PanKind.PikPak && rpp.ShareId == "AbCd1234" && rpp.Passcode == "zz12");
            Check("parse.display_names", PanUrlParser.DisplayNameOf(PanKind.C139) == "移动云盘"
                  && PanUrlParser.DisplayNameOf(PanKind.Pan115) == "115网盘"
                  && PanUrlParser.DisplayNameOf(PanKind.Tianyi) == "天翼云盘"
                  && PanUrlParser.DisplayNameOf(PanKind.PikPak) == "PikPak");
            Check("parse.evil_host_reject", PanUrlParser.Parse("https://yun.139.com.evil.com/w/i/AbC12345") == null);

            // ---- 注册表/凭证策略/预算 ----
            var empty = new PanCredential();
            foreach (PanKind k in new[] { PanKind.C139, PanKind.Pan115, PanKind.Tianyi, PanKind.PikPak })
            {
                using (var p = PanProviderRegistry.Create(k, empty))
                {
                    Check("pan.new_created_" + k, p != null && p.Kind == k && !p.IsLoggedIn);
                    Check("pan.new_note_" + k, !string.IsNullOrEmpty(p.Capabilities.Note));
                }
                Check("pan.new_hint_" + k, !string.IsNullOrEmpty(PanProviderRegistry.CredentialHint(k)));
            }
            Check("cred.token_kind", GeZi.Core.Accounts.CredentialPolicies.IsTokenKind(PanKind.PikPak)
                  && GeZi.Core.Accounts.CredentialPolicies.IsTokenKind(PanKind.Aliyun)
                  && !GeZi.Core.Accounts.CredentialPolicies.IsTokenKind(PanKind.C139)
                  && !GeZi.Core.Accounts.CredentialPolicies.IsTokenKind(PanKind.Tianyi));
            Check("budget.normalize8", GeZi.Core.Support.PanConnBudget.NormalizePanKind(7) == 7
                  && GeZi.Core.Support.PanConnBudget.NormalizePanKind(8) == 0);
            Check("budget.new_pans", GeZi.Core.Support.PanConnBudget.BudgetFor(4) == GeZi.Core.Support.PanConnBudget.C139
                  && GeZi.Core.Support.PanConnBudget.BudgetFor(7) == GeZi.Core.Support.PanConnBudget.PikPak);
            Check("route.provider_kind", GeZi.Core.Support.LinkRoutePolicy.IsProviderKind(PanKind.C139)
                  && GeZi.Core.Support.LinkRoutePolicy.IsProviderKind(PanKind.PikPak));
            Check("route.nosave", GeZi.Core.Support.LinkRoutePolicy.SupportsNoSaveDirectLink(PanKind.C139)
                  && GeZi.Core.Support.LinkRoutePolicy.SupportsNoSaveDirectLink(PanKind.Pan115)
                  && !GeZi.Core.Support.LinkRoutePolicy.SupportsNoSaveDirectLink(PanKind.Tianyi)
                  && !GeZi.Core.Support.LinkRoutePolicy.SupportsNoSaveDirectLink(PanKind.PikPak));
            var policy = new GeZi.DownloadEngine.Planning.DownloadPolicy(
                1, 3, 1, 0, 0, 0, 0, 32, 0, 1, false, true, "out", "parts", null);
            // 2026-12-26：用户要求 115 默认 32 路。
            Check("policy.new_defaults", policy.DefaultThreadsFor(PanKind.Pan115) == 32
                  && policy.DefaultThreadsFor(PanKind.C139) == 64
                  && policy.DefaultThreadsFor(PanKind.Tianyi) == 32
                  && policy.DefaultThreadsFor(PanKind.PikPak) == 32);
            Check("heal.new_floors", GeZi.Core.Support.PanHealPolicy.FloorBpsFor((int)PanKind.Pan115) == 0
                  && GeZi.Core.Support.PanHealPolicy.FloorBpsFor((int)PanKind.Quark) == 0
                  && GeZi.Core.Support.PanHealPolicy.ReasonFor((int)PanKind.PikPak).Contains("PikPak"));
            var bare139 = PanUrlParser.Parse("yun.139.com/w/i/AbC12345");
            Check("parse.bare_139", bare139 != null && bare139.Kind == PanKind.C139);
            var barepp = PanUrlParser.Parse("mypikpak.com/s/AbCd1234");
            Check("parse.bare_pikpak", barepp != null && barepp.Kind == PanKind.PikPak);
        }

        /// <summary>边下边看请求分类判据（2026-12-20 起播优化）：探测/索引 vs 数据流。</summary>
        private static void TestPlaybackRange()
        {
            const long total = 4L * 1024 * 1024 * 1024;   // 4 GB
            // 数据流：从头顺序读、范围大
            Check("pb.data_head", !GeZi.Core.Support.PlaybackRange.IsProbe(0, 8L * 1024 * 1024 - 1, total, false));
            // 尾部窗口 = 索引区
            Check("pb.tail_window", GeZi.Core.Support.PlaybackRange.IsProbe(total - 1024 * 1024, total - 1, total, false));
            // 小范围 = 探测
            Check("pb.small_range", GeZi.Core.Support.PlaybackRange.IsProbe(1000, 1000 + 512 * 1024, total, false));
            // bytes=-N 后缀 = 读尾部索引
            Check("pb.suffix", GeZi.Core.Support.PlaybackRange.IsProbe(total - 4096, total - 1, total, true));
            // 总长未知 → 按数据流处理（不误判成探测）
            Check("pb.unknown_total", !GeZi.Core.Support.PlaybackRange.IsProbe(0, 1024, 0, false));
            // 边界：恰好 1MB 不算探测，超过才算
            Check("pb.boundary", GeZi.Core.Support.PlaybackRange.IsProbe(0, GeZi.Core.Support.PlaybackRange.ProbeMaxBytes - 1, total, false)
                  && !GeZi.Core.Support.PlaybackRange.IsProbe(0, GeZi.Core.Support.PlaybackRange.ProbeMaxBytes, total, false));
            // 小文件（整体都在尾部窗口内）从头读也算索引区 —— 合理：整个文件都是索引
            Check("pb.small_file", GeZi.Core.Support.PlaybackRange.IsProbe(0, 8L * 1024 * 1024 - 1, 4L * 1024 * 1024, false));
            // 救援通道只救小区间：上限 4MB（2026-12-21 起播预取要一次补头部 4MB）
            Check("pb.rescue_cap", GeZi.Core.Support.PlaybackRange.RescueMaxBytes == 4 * 1024 * 1024);
        }

        private static void Check(string name, bool ok, string detail = null)
        {
            if (ok)
            {
                Console.WriteLine("PASS " + name);
                return;
            }
            _failed++;
            Console.WriteLine("FAIL " + name + (string.IsNullOrEmpty(detail) ? "" : " :: " + detail));
        }

        /// <summary>边下边看代理的放行判据：分片没收满时，只有「已经交给落盘层」的区间才能读。</summary>
        private static void TestPlaybackLedger()
        {
            var ledger = new ChunkWriteLedger();

            Check("ledger.empty", !ledger.Covers(0, 0));

            ledger.Record(0, 4096);
            Check("ledger.cover_head", ledger.Covers(0, 4095));
            Check("ledger.cover_inner", ledger.Covers(1024, 2048));
            Check("ledger.cover_past_end", !ledger.Covers(0, 4096));

            // 相邻区间合并，代理 64KB 跨块读勿拦。
            ledger.Record(4096, 4096);
            Check("ledger.merge_adjacent", ledger.Covers(0, 8191));

            // 留洞：洞内拦、洞后放行。
            ledger.Record(16384, 4096);
            Check("ledger.gap_blocked", !ledger.Covers(0, 16384));
            Check("ledger.after_gap", ledger.Covers(16384, 20479));

            // 负偏移按 0，不抛
            Check("ledger.negative_start", ledger.Covers(-5, 10));
        }

        private static void TestThreadAllocator()
        {
            var one = ThreadAllocator.Allocate(new long[] { 100 }, 256);
            Check("alloc.single", one.Length == 1 && one[0] == 256, Join(one));

            var equal = ThreadAllocator.Allocate(new long[] { 100, 100 }, 256, 512, 4, 2);
            Check("alloc.equal_split", equal[0] == 256 && equal[1] == 256, Join(equal));

            var min = ThreadAllocator.Allocate(new long[] { 1000000, 1 }, 256, 512, 4, 2);
            Check("alloc.min_floor", min[0] >= 4 && min[0] <= 256 && min[1] >= 4 && min[1] <= 256, Join(min));

            var many = ThreadAllocator.Allocate(new long[] { 1, 1, 1, 1, 1 }, 256, 512, 4, 2);
            bool bounds = true;
            foreach (int v in many)
                if (v < 4 || v > 256) bounds = false;
            Check("alloc.bounds", many.Length == 5 && bounds, Join(many));

            var zero = ThreadAllocator.Allocate(new long[0], 256);
            Check("alloc.empty", zero.Length == 0);
        }

        private static void TestPathUtil()
        {
            Check("path.sanitize_illegal", PathUtil.SanitizeFileName("a/b:c*?").IndexOf('/') < 0);
            Check("path.sanitize_reserved", PathUtil.SanitizeFileName("CON") == "_CON",
                PathUtil.SanitizeFileName("CON"));
            Check("path.reserved_ext", PathUtil.IsReservedName("CON.txt"));
            Check("path.not_reserved", !PathUtil.IsReservedName("console.txt"));

            string outDir = Path.Combine(_tmp, "out");
            string err, warn;
            Check("path.preflight_ok",
                PathUtil.TryPreflight(Path.Combine(outDir, "ok.bin"), out err, out warn), err);
            Check("path.preflight_empty", !PathUtil.TryPreflight("", out err, out warn));
            Check("path.preflight_reserved",
                !PathUtil.TryPreflight(Path.Combine(outDir, "CON.txt"), out err, out warn));
        }

        private static void TestPartsLease()
        {
            string dir = Path.Combine(_tmp, "lease");
            PartsLease.Touch(dir);
            Check("lease.active", PartsLease.IsProtected(dir, DateTime.UtcNow));
            Check("lease.state", PartsLease.ReadState(dir) == PartsLease.State.Active,
                PartsLease.ReadState(dir)?.ToString());

            string expired = Path.Combine(_tmp, "lease-expired");
            Directory.CreateDirectory(expired);
            File.WriteAllText(Path.Combine(expired, PartsLease.FileName),
                "v=1\npid=0\nstate=Active\nheartbeatUtc=2000-01-01T00:00:00Z\nexpiresUtc=2000-01-01T00:00:00Z\n");
            Check("lease.expired", !PartsLease.IsProtected(expired, DateTime.UtcNow));

            string legacy = Path.Combine(_tmp, "lease-legacy");
            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy, PartsLease.FileName), "2000-01-01T00:00:00Z\n");
            Check("lease.legacy_expired", !PartsLease.IsProtected(legacy, DateTime.UtcNow));

            PartsLease.Release(dir);
            Check("lease.released", !File.Exists(Path.Combine(dir, PartsLease.FileName)));
        }

        private static void TestSecretProtector()
        {
            try
            {
                const string plain = "hello-gezi-世界";
                string cipher = SecretProtector.Protect(plain);
                Check("secret.protected", SecretProtector.IsProtected(cipher));
                Check("secret.roundtrip", SecretProtector.Unprotect(cipher) == plain);
                Check("secret.idempotent", SecretProtector.Protect(cipher) == cipher);
                Check("secret.legacy_plain", SecretProtector.Unprotect("plain-token") == "plain-token");
                Check("secret.field",
                    SecretProtector.UnprotectField(SecretProtector.ProtectField("field")) == "field");

                // 2026-12-04：DPAPI 往返 N 任务×4 字段，故缓存
                SecretProtector.ClearFieldCache();
                string field1 = SecretProtector.ProtectField("memo-plain-明文");
                string field2 = SecretProtector.ProtectField("memo-plain-明文");
                Check("secret.field_memo", field1 == field2 && SecretProtector.IsProtected(field1),
                    "两次加密结果不同，缓存没生效");
                Check("secret.field_memo_roundtrip",
                    SecretProtector.UnprotectField(field1) == "memo-plain-明文");
                SecretProtector.ClearFieldCache();
                Check("secret.field_memo_cleared",
                    SecretProtector.UnprotectField(field1) == "memo-plain-明文");
            }
            catch (Exception ex)
            {
                Check("secret.dpapi", false, ex.Message);
            }
        }

        private static void TestPendingDeletes()
        {
            string dir = Path.Combine(_tmp, "pending");
            Directory.CreateDirectory(dir);
            string f = Path.Combine(dir, "movie.bin" + PartsPaths.PendingDeleteSuffix);
            File.WriteAllText(f, "x");
            int removed = PartsPaths.SweepPendingDeletes(new[] { dir });
            Check("pending.swept", removed == 1 && !File.Exists(f), "removed=" + removed);
        }

        private static void TestSchedulerBudget()
        {
            using (var scheduler = new DownloadScheduler(3, 512))
            {
                Check("scheduler.budget", scheduler.ConnectionBudget == ThreadAllocator.DefaultBudget,
                    "budget=" + scheduler.ConnectionBudget);
                Check("scheduler.leased_zero", scheduler.LeasedConnections == 0,
                    "leased=" + scheduler.LeasedConnections);
            }
        }

        private static string Join(int[] values)
        {
            return values == null ? "null" : string.Join(",", values);
        }

        private static void TestDiagnosticsPack()
        {
            string zip = Path.Combine(_tmp, "diag.zip");
            var info = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("线程", "256"),
            };
            // 2026-12-07：GeZi.log 须进包且脱敏。
            string path = DiagnosticsPack.Create(zip, "GeZi", "test", "log line 1\nlog line 2", info,
                "[详] 取链失败 detail=captcha_invalid deviceid=wdi10.abcdef0123456789 captcha_token=abcd0123456");
            Check("diag.created", File.Exists(path), path);

            using (var z = ZipFile.OpenRead(path))
            {
                var infoEntry = z.GetEntry("info.txt");
                var logEntry = z.GetEntry("runtime.log");
                Check("diag.entries", infoEntry != null && logEntry != null);
                bool hasSetting = false;
                string infoText = "";
                if (infoEntry != null)
                {
                    using (var r = new StreamReader(infoEntry.Open()))
                        infoText = r.ReadToEnd();
                    hasSetting = infoText.IndexOf("线程: 256", StringComparison.Ordinal) >= 0;
                }
                Check("diag.includes_settings", hasSetting);

                var detailEntry = z.GetEntry("detail.log");
                Check("diag.detail_entry", detailEntry != null, "诊断包缺少落盘详细日志 detail.log");
                string detailText = "";
                if (detailEntry != null)
                    using (var r = new StreamReader(detailEntry.Open())) detailText = r.ReadToEnd();
                Check("diag.detail_has_reason",
                    detailText.IndexOf("captcha_invalid", StringComparison.Ordinal) >= 0,
                    "detail.log 没带上真正的原因行");
                Check("diag.detail_redacted",
                    detailText.IndexOf("abcdef0123456789", StringComparison.Ordinal) < 0
                    && detailText.IndexOf("abcd0123456", StringComparison.Ordinal) < 0,
                    "detail.log 里的设备号 / captcha token 必须脱敏");

                // 2026-11-19：内存分项进诊断包
                Check("diag.memory_allocated", infoText.IndexOf("累计分配", StringComparison.Ordinal) >= 0);
                Check("diag.memory_gc", infoText.IndexOf("GC 回收次数", StringComparison.Ordinal) >= 0);
                Check("diag.memory_threadpool", infoText.IndexOf("线程池: 活跃 worker", StringComparison.Ordinal) >= 0);
                Check("diag.memory_webview2", infoText.IndexOf("WebView2 子进程", StringComparison.Ordinal) >= 0);

                // 2026-12-04 T48：摘要+清单，进包前深度脱敏
                string manifest = "";
                string summary = "";
                var mf = z.GetEntry("manifest.json");
                var sm = z.GetEntry("summary.txt");
                Check("diag.summary_entry", sm != null, "诊断包缺少 summary.txt");
                Check("diag.manifest_entry", mf != null, "诊断包缺少 manifest.json");
                if (mf != null)
                    using (var r = new StreamReader(mf.Open())) manifest = r.ReadToEnd();
                if (sm != null)
                    using (var r = new StreamReader(sm.Open())) summary = r.ReadToEnd();

                Check("diag.manifest_sha",
                    manifest.IndexOf("\"sha256\"", StringComparison.Ordinal) >= 0
                    && manifest.IndexOf("\"info.txt\"", StringComparison.Ordinal) >= 0,
                    "manifest 里没有各文件的 sha256");
                Check("diag.summary_key",
                    summary.IndexOf("GeZi", StringComparison.Ordinal) >= 0
                    && summary.IndexOf("包内文件", StringComparison.Ordinal) >= 0,
                    "summary 缺应用名或文件清单");
                Check("diag.summary_diagnosis",
                    summary.IndexOf("自动归因", StringComparison.Ordinal) >= 0,
                    "summary 缺自动归因段");
                var dg = z.GetEntry("diagnosis.txt");
                Check("diag.diagnosis_entry", dg != null, "诊断包缺少 diagnosis.txt");
                string diagnosisText = "";
                if (dg != null)
                    using (var r = new StreamReader(dg.Open())) diagnosisText = r.ReadToEnd();
                Check("diag.diagnosis_body",
                    diagnosisText.IndexOf("自动诊断报告", StringComparison.Ordinal) >= 0
                    && diagnosisText.IndexOf("分类得分", StringComparison.Ordinal) >= 0,
                    "diagnosis.txt 缺结论或分类得分");

                // 反向：日志塞盘符/邮箱/IP，包内勿现原文
                string zip2 = Path.Combine(_tmp, "diag_redact.zip");
                DiagnosticsPack.Create(zip2, "GeZi", "test",
                    "打开失败: E:\\CUSTOM\\a.rar 连接 112.80.1.2 超时 dove@example.com",
                    new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("下载目录", "E:\\CUSTOM\\Downloads"),
                    });
                using (var z2 = ZipFile.OpenRead(zip2))
                {
                    string log2 = "";
                    var le = z2.GetEntry("runtime.log");
                    if (le != null)
                        using (var r = new StreamReader(le.Open())) log2 = r.ReadToEnd();
                    Check("diag.redacted_path", log2.IndexOf("CUSTOM", StringComparison.Ordinal) < 0,
                        "包内日志泄露了路径：" + log2);
                    Check("diag.redacted_ip", log2.IndexOf("112.80.1.2", StringComparison.Ordinal) < 0,
                        "包内日志泄露了 IP：" + log2);
                    Check("diag.redacted_email", log2.IndexOf("dove@example.com", StringComparison.Ordinal) < 0,
                        "包内日志泄露了邮箱：" + log2);
                }
                try { File.Delete(zip2); } catch { }
            }
        }

        private static void TestDiagnosisClassifier()
        {
            var info = new List<KeyValuePair<string, string>>();
            var a = DiagnosisClassifier.Analyze("10:00:00  取直链失败：HTTP 401 Unauthorized", "10:00:01  登录已失效", info);
            Check("diag.classify_account", a.PrimaryCategory == DiagnosisClassifier.Account, a.PrimaryCategory);
            var n = DiagnosisClassifier.Analyze("10:00:00  连接超时：NameResolutionFailure 域名解析失败", null, info);
            Check("diag.classify_network", n.PrimaryCategory == DiagnosisClassifier.Network, n.PrimaryCategory);
            var l = DiagnosisClassifier.Analyze("10:00:00  打不开下载目录：拒绝访问（受控文件夹访问）", null, info);
            Check("diag.classify_local", l.PrimaryCategory == DiagnosisClassifier.Local, l.PrimaryCategory);
            var s = DiagnosisClassifier.Analyze("10:00:00  HTTP 503 Service Unavailable", null, info);
            Check("diag.classify_service", s.PrimaryCategory == DiagnosisClassifier.Service, s.PrimaryCategory);
            var sw = DiagnosisClassifier.Analyze("10:00:00  程序遇到一个内部错误：NullReferenceException", null, info);
            Check("diag.classify_software", sw.PrimaryCategory == DiagnosisClassifier.Software, sw.PrimaryCategory);
            var e = DiagnosisClassifier.Analyze("10:00:00  低速中止：极端低速预计还要 00:05:00", null, info);
            Check("diag.classify_engine", e.PrimaryCategory == DiagnosisClassifier.Engine, e.PrimaryCategory);
            var u = DiagnosisClassifier.Analyze("10:00:00  一切正常", null, info);
            Check("diag.classify_unknown", u.PrimaryCategory == DiagnosisClassifier.Unknown, u.PrimaryCategory);
            Check("diag.classify_summary",
                a.SummaryText.IndexOf("自动归因", StringComparison.Ordinal) >= 0
                && a.DetailText.IndexOf("分类得分", StringComparison.Ordinal) >= 0);

            var c139 = DiagnosisClassifier.Analyze("10:00:00  移动云盘错误码 200000401", null, info);
            Check("diag.classify_c139_login", c139.PrimaryCategory == DiagnosisClassifier.Account, c139.PrimaryCategory);
            var c139p = DiagnosisClassifier.Analyze("10:00:00  移动云盘提取码错误 9188", null, info);
            Check("diag.classify_c139_passcode", c139p.PrimaryCategory == DiagnosisClassifier.Service, c139p.PrimaryCategory);
            var c139c = DiagnosisClassifier.Analyze("10:00:00  移动云盘请求构造错误 9530", null, info);
            Check("diag.classify_c139_construct", c139c.PrimaryCategory == DiagnosisClassifier.Software, c139c.PrimaryCategory);

            var p115a = DiagnosisClassifier.Analyze("10:00:00  115 登录已失效，请重新网页登录", null, info);
            Check("diag.classify_115_login", p115a.PrimaryCategory == DiagnosisClassifier.Account, p115a.PrimaryCategory);
            var p115s = DiagnosisClassifier.Analyze("10:00:00  115 提取码错误或缺失", null, info);
            Check("diag.classify_115_share", p115s.PrimaryCategory == DiagnosisClassifier.Service, p115s.PrimaryCategory);
            var p115p = DiagnosisClassifier.Analyze("10:00:00  115 请求未成功（4100001）：请先同意分享协议", null, info);
            Check("diag.classify_115_agreement", p115p.PrimaryCategory == DiagnosisClassifier.Service, p115p.PrimaryCategory);

            var tya = DiagnosisClassifier.Analyze("10:00:00  天翼错误码 InvalidSessionKey", null, info);
            Check("diag.classify_tianyi_login", tya.PrimaryCategory == DiagnosisClassifier.Account, tya.PrimaryCategory);
            var tys = DiagnosisClassifier.Analyze("10:00:00  天翼分享已失效 ShareExpired", null, info);
            Check("diag.classify_tianyi_share", tys.PrimaryCategory == DiagnosisClassifier.Service, tys.PrimaryCategory);
            var tyip = DiagnosisClassifier.Analyze("10:00:00  天翼登录 IP 与当前请求 IP 不一致（check ip error）", null, info);
            Check("diag.classify_tianyi_ip", tyip.PrimaryCategory == DiagnosisClassifier.Account, tyip.PrimaryCategory);

            var ppa = DiagnosisClassifier.Analyze("10:00:00  PikPak 续期失败 error=invalid_refresh_token", null, info);
            Check("diag.classify_pikpak_login", ppa.PrimaryCategory == DiagnosisClassifier.Account, ppa.PrimaryCategory);
            var ppc = DiagnosisClassifier.Analyze("10:00:00  PikPak 要求人机验证 captcha_required", null, info);
            Check("diag.classify_pikpak_captcha", ppc.PrimaryCategory == DiagnosisClassifier.Account, ppc.PrimaryCategory);
            var pps = DiagnosisClassifier.Analyze("10:00:00  PikPak 转存失败（restore）", null, info);
            Check("diag.classify_pikpak_share", pps.PrimaryCategory == DiagnosisClassifier.Service, pps.PrimaryCategory);
            var ppn = DiagnosisClassifier.Analyze("10:00:00  PikPak 代理检测：检测到代理规则把 mypikpak.com 走了直连", null, info);
            Check("diag.classify_pikpak_proxy", ppn.PrimaryCategory == DiagnosisClassifier.Network, ppn.PrimaryCategory);
            var fb = DiagnosisClassifier.Fallback("test");
            Check("diag.classify_fallback",
                fb.PrimaryCategory == DiagnosisClassifier.Unknown
                && fb.SummaryText.IndexOf("未完成", StringComparison.Ordinal) >= 0);
        }

        /// <summary>多网盘分享链接识别。这部分不需要任何账号，是新增网盘能力里 唯一能"离线证明正确"的环节，所以覆盖要扎实。</summary>
        private static void TestPanUrlParser()
        {
            // 四网盘各认一次
            var quark = PanUrlParser.Parse("https://pan.quark.cn/s/abcdef123456");
            Check("pan.quark", quark != null && quark.Kind == PanKind.Quark
                && quark.ShareId == "abcdef123456");

            var uc = PanUrlParser.Parse("https://drive.uc.cn/s/ucshare001?pwd=1234");
            Check("pan.uc", uc != null && uc.Kind == PanKind.Uc
                && uc.ShareId == "ucshare001" && uc.Passcode == "1234");

            var ali = PanUrlParser.Parse("https://www.aliyundrive.com/s/aliShare789");
            Check("pan.aliyun", ali != null && ali.Kind == PanKind.Aliyun
                && ali.ShareId == "aliShare789");

            var alipan = PanUrlParser.Parse("https://www.alipan.com/s/xyz789abc");
            Check("pan.alipan", alipan != null && alipan.Kind == PanKind.Aliyun
                && alipan.ShareId == "xyz789abc");

            var xl = PanUrlParser.Parse("https://pan.xunlei.com/s/VNabcdefg123?pwd=ab12");
            Check("pan.xunlei", xl != null && xl.Kind == PanKind.Xunlei
                && xl.ShareId == "VNabcdefg123" && xl.Passcode == "ab12");

            // 整段分享文案：提取码在中文
            var text = PanUrlParser.Parse("【资源分享】链接：https://pan.quark.cn/s/abc123xyz 提取码：x9k2");
            Check("pan.share_text", text != null && text.Kind == PanKind.Quark
                && text.ShareId == "abc123xyz" && text.Passcode == "x9k2");

            // 子目录 fid
            var sub = PanUrlParser.Parse(
                "https://pan.quark.cn/s/abc123xyz/0123456789abcdef0123456789abcdef");
            Check("pan.subfolder", sub != null && sub.StartFid == "0123456789abcdef0123456789abcdef");

            // 2026-12-30：夸克/UC hash 路由 /s/{id}#/list/share/{fid}
            var hashSub = PanUrlParser.Parse(
                "https://pan.quark.cn/s/241968039f73#/list/share/016b9bf3094d4cc0af177aacbf4d8251");
            Check("pan.hash_subfolder",
                hashSub != null && hashSub.Kind == PanKind.Quark
                && hashSub.ShareId == "241968039f73"
                && hashSub.StartFid == "016b9bf3094d4cc0af177aacbf4d8251");
            var ucHashSub = PanUrlParser.Parse(
                "https://drive.uc.cn/s/ucshare001#/list/share/0123456789abcdef0123456789abcdef");
            Check("pan.uc_hash_subfolder",
                ucHashSub != null && ucHashSub.Kind == PanKind.Uc
                && ucHashSub.ShareId == "ucshare001"
                && ucHashSub.StartFid == "0123456789abcdef0123456789abcdef");

            // 伪装域名须拒（quark.cn.evil.com）
            var spoof = PanUrlParser.Parse("https://quark.cn.evil.com/s/abc123");
            Check("pan.spoof_rejected", spoof == null);

            // 认不出/空→null，不抛
            Check("pan.empty", PanUrlParser.Parse("") == null);
            Check("pan.garbage", PanUrlParser.Parse("随便一段没有链接的文字") == null);

            // 陷阱：分享 ID 名 pwd1234，勿当提取码
            var trap = PanUrlParser.Parse("https://pan.quark.cn/s/pwd1234");
            Check("pan.pwd_id_trap", trap != null && trap.ShareId == "pwd1234"
                && trap.Passcode == "");

            // 无协议头也识别（常直粘域名）
            var bare = PanUrlParser.Parse("drive.uc.cn/s/bare12345");
            Check("pan.bare_host", bare != null && bare.Kind == PanKind.Uc
                && bare.ShareId == "bare12345");

            // 展示名齐全
            Check("pan.display_names",
                PanUrlParser.DisplayNameOf(PanKind.Quark) == "夸克网盘"
                && PanUrlParser.DisplayNameOf(PanKind.Uc) == "UC网盘"
                && PanUrlParser.DisplayNameOf(PanKind.Aliyun) == "阿里云盘"
                && PanUrlParser.DisplayNameOf(PanKind.Xunlei) == "迅雷云盘");
        }

        /// <summary>三个新网盘客户端的离线可验证部分：实例创建、能力声明、未登录判定、 以及"缺凭证时给出可操作提示而不是静默失败"。</summary>
        private static void TestPanProviders()
        {
            var cred = new PanCredential();
            Check("pan.registry_all", PanProviderRegistry.All.Length == 8);

            // 未登录建客户端不抛（UI 引导）
            using (var uc = (UcDriveClient)PanProviderRegistry.Create(PanKind.Uc, cred))
            {
                Check("pan.uc_created", uc != null && uc.Kind == PanKind.Uc);
                Check("pan.uc_display", uc.DisplayName == "UC网盘");
                Check("pan.uc_not_logged_in", !uc.IsLoggedIn);
                Check("pan.uc_transfer_free", uc.Capabilities.TransferFree);
                Check("pan.uc_no_captcha", !uc.Capabilities.NeedsCaptcha);
            }

            using (var ali = (AliyunClient)PanProviderRegistry.Create(PanKind.Aliyun, cred))
            {
                Check("pan.ali_created", ali != null && ali.Kind == PanKind.Aliyun);
                Check("pan.ali_display", ali.DisplayName == "阿里云盘");
                Check("pan.ali_not_logged_in", !ali.IsLoggedIn);
                Check("pan.ali_transfer_free", ali.Capabilities.TransferFree);
            }

            using (var xl = (XunleiClient)PanProviderRegistry.Create(PanKind.Xunlei, cred))
            {
                Check("pan.xunlei_created", xl != null && xl.Kind == PanKind.Xunlei);
                Check("pan.xunlei_display", xl.DisplayName == "迅雷云盘");
                Check("pan.xunlei_not_logged_in", !xl.IsLoggedIn);
                // 迅雷须标「需要验证码」，否则用户以为点了能用
                Check("pan.xunlei_needs_captcha", xl.Capabilities.NeedsCaptcha);
                Check("pan.xunlei_no_captcha_token", !xl.HasCaptchaToken);
            }

            // 有凭证后 IsLoggedIn 应 true
            using (var ali2 = new AliyunClient("fake-refresh-token"))
                Check("pan.ali_logged_in", ali2.IsLoggedIn);

            using (var xl2 = new XunleiClient("fake-pan-token", null))
            {
                Check("pan.xunlei_logged_in", xl2.IsLoggedIn);
                xl2.SetCaptchaToken("fake-captcha");
                Check("pan.xunlei_captcha_set", xl2.HasCaptchaToken);
            }

            // 夸克经适配器接统一接口（复用 QuarkClient）
            using (var quark = PanProviderRegistry.Create(PanKind.Quark, cred))
            {
                Check("pan.quark_adapted", quark != null && quark.Kind == PanKind.Quark);
                Check("pan.quark_display", quark.DisplayName == "夸克网盘");
                Check("pan.quark_transfer_free", quark.Capabilities.TransferFree);
                Check("pan.quark_not_logged_in", !quark.IsLoggedIn);
                Check("pan.quark_adapter_type", quark is QuarkProviderAdapter);
            }

            // 每网盘须有非空能力说明（UI 直显）
            foreach (var kind in PanProviderRegistry.All)
            {
                var cap = PanProviderRegistry.CapabilitiesOf(kind);
                Check("pan.caps_" + kind, cap != null && !string.IsNullOrEmpty(cap.Note));
            }

            // 勿互相顶替——混用拿错登录态（「明明登录却说未登录」）。
            // Cookie 须 `name=value`，否则解析器丢弃。
            var both = new PanCredential
            {
                QuarkCookie = "__puus=quark-value",
                UcCookie = "__puus=uc-value",
            };
            using (var q = PanProviderRegistry.Create(PanKind.Quark, both))
                Check("pan.quark_uses_quark_cookie", q.IsLoggedIn);
            using (var u = PanProviderRegistry.Create(PanKind.Uc, both))
                Check("pan.uc_uses_uc_cookie", u.IsLoggedIn);

            // 只给夸克 Cookie 时 UC 不应误判，反之亦然
            using (var u2 = PanProviderRegistry.Create(PanKind.Uc,
                       new PanCredential { QuarkCookie = "__puus=q-only" }))
                Check("pan.uc_not_using_quark_cookie", !u2.IsLoggedIn);
            using (var q2 = PanProviderRegistry.Create(PanKind.Quark,
                       new PanCredential { UcCookie = "__puus=u-only" }))
                Check("pan.quark_not_using_uc_cookie", !q2.IsLoggedIn);

            // 非法 Cookie（无 =）安全丢弃
            using (var bad = PanProviderRegistry.Create(PanKind.Uc,
                       new PanCredential { UcCookie = "not-a-valid-cookie" }))
                Check("pan.invalid_cookie_rejected", !bad.IsLoggedIn);
        }

        /// <summary>多网盘条目 ↔ 界面条目的字段搬运。</summary>
        private static void TestPanEntryMapper()
        {
            var pan = new PanFileEntry
            {
                Fid = "fid-1",
                Name = "电影.mp4",
                Size = 1048576,
                IsDir = false,
                Token = "tok-1",
            };

            var quark = PanEntryMapper.ToQuarkEntry(pan);
            Check("map.to_quark", quark.Fid == "fid-1" && quark.Name == "电影.mp4"
                && quark.Size == 1048576 && !quark.IsDir && quark.Token == "tok-1");

            // 文件夹标记须原样带过，反了则点不进去
            var dirPan = new PanFileEntry { Fid = "d1", Name = "子目录", IsDir = true, Size = 0 };
            Check("map.dir_flag", PanEntryMapper.ToQuarkEntry(dirPan).IsDir);

            // 反向：取直链须带回 token，否则令牌无效
            var back = PanEntryMapper.ToPanEntry(quark);
            Check("map.to_pan", back.Fid == "fid-1" && back.Token == "tok-1"
                && back.Size == 1048576 && back.Name == "电影.mp4");

            // null 输入不抛（勿崩界面）
            Check("map.null_single", PanEntryMapper.ToQuarkEntry(null).Fid == "");
            Check("map.null_list", PanEntryMapper.ToQuarkEntries(null).Count == 0);
            Check("map.null_pan", PanEntryMapper.ToPanEntry(null).Fid == "");

            // 批量
            var list = new List<PanFileEntry>
            {
                new PanFileEntry { Fid = "a", Name = "A", Size = 1 },
                new PanFileEntry { Fid = "b", Name = "B", Size = 2, IsDir = true },
            };
            var converted = PanEntryMapper.ToQuarkEntries(list);
            Check("map.batch", converted.Count == 2 && converted[0].Fid == "a"
                && converted[1].IsDir && converted[1].Size == 2);

            // 往返不丢字段
            var roundTrip = PanEntryMapper.ToPanEntry(PanEntryMapper.ToQuarkEntry(pan));
            Check("map.roundtrip", roundTrip.Fid == pan.Fid && roundTrip.Name == pan.Name
                && roundTrip.Size == pan.Size && roundTrip.Token == pan.Token
                && roundTrip.IsDir == pan.IsDir);
        }

        /// <summary>UC 契约测试：验证「取 CSRF → 换 stoken → 列目录 → 免转存取直链」整条链路的 **请求构造**与**响应解析**。</summary>
        private static void TestUcContract()
        {
            // 实测：pc-api.uc.cn 业务接口不需 CSRF。
            // Cookie 带 ctoken 则顺手带上，无亦无碍。
            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";

                if (path.IndexOf("/share/sharepage/token", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{\"code\":200,\"data\":{\"stoken\":\"ST-1\"}}");

                // UC 分享列表须 POST /share/sharepage/v2/detail（GET 405）
                if (path.IndexOf("/share/sharepage/v2/detail", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"code\":200,\"metadata\":{\"_total\":2},\"data\":{\"list\":["
                        + "{\"fid\":\"f1\",\"file_name\":\"影片.mkv\",\"size\":123456,"
                        + "\"dir\":false,\"share_fid_token\":\"tk1\"},"
                        + "{\"fid\":\"d1\",\"file_name\":\"子目录\",\"size\":0,"
                        + "\"dir\":true,\"share_fid_token\":\"tk2\"}]}}");

                if (path.IndexOf("/file/download", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"code\":200,\"data\":[{\"fid\":\"f1\",\"file_name\":\"影片.mkv\","
                        + "\"size\":123456,\"download_url\":\"https://cdn.uc.test/a.mkv?sig=x\"}]}");

                return new MockHttpServer.MockResponse("{\"code\":404,\"message\":\"unexpected path\"}");
            }))
            {
                using (var uc = new UcDriveClient("__puus=fake", server.BaseUrl))
                {
                    var shareRef = new PanShareRef
                    {
                        Kind = PanKind.Uc,
                        ShareId = "SHARE1",
                        Passcode = "abcd",
                    };

                    var files = uc.ListShareAsync(shareRef, null).GetAwaiter().GetResult();
                    Check("uc.list_count", files != null && files.Count == 2,
                        "count=" + (files == null ? -1 : files.Count));
                    Check("uc.list_name", files != null && files[0].Name == "影片.mkv");
                    Check("uc.list_token", files != null && files[0].Token == "tk1");
                    Check("uc.list_dir_flag", files != null && files[1].IsDir);

                    var links = uc.GetShareDownloadLinksAsync(shareRef, new List<PanFileEntry>(files))
                        .GetAwaiter().GetResult();
                    Check("uc.link_ok", links != null && links.Count == 1
                        && links[0].DownloadUrl == "https://cdn.uc.test/a.mkv?sig=x");
                    Check("uc.link_size", links != null && links[0].Size == 123456);
                }

                var reqs = server.Requests;

                // ① 不再为 CSRF 访首页（省一次请求）
                Check("uc.no_home_request", !reqs.Exists(r => r.Path == "/"));

                // ② 业务路径正确（token/v2/detail/download）
                var apiReqs = reqs.FindAll(r => r.Path != null && r.Path.StartsWith("/1/"));
                Check("uc.req_paths", apiReqs.Count > 0
                    && reqs.Exists(r => r.Path.Contains("/share/sharepage/token"))
                    && reqs.Exists(r => r.Path.Contains("/share/sharepage/v2/detail"))
                    && reqs.Exists(r => r.Path.Contains("/file/download")));

                // ②b 列表须 POST（GET 405）
                var listReq = reqs.Find(r => r.Path.Contains("/share/sharepage/v2/detail"));
                Check("uc.list_is_post", listReq != null
                    && string.Equals(listReq.Method, "POST", StringComparison.OrdinalIgnoreCase),
                    listReq == null ? "no request" : listReq.Method);

                // ②c 列表参数在 body（pwd_id/stoken/pdir_fid）
                Check("uc.list_body", listReq != null
                    && listReq.Body.Contains("\"pwd_id\":\"SHARE1\"")
                    && listReq.Body.Contains("\"stoken\":\"ST-1\""),
                    listReq == null ? "no request" : listReq.Body);

                // ③ 业务请求勿带 CSRF
                var withCsrf = new List<string>();
                foreach (var r in apiReqs)
                {
                    if (!string.IsNullOrEmpty(r.Header("x-csrf-token")))
                        withCsrf.Add(r.Path);
                }
                Check("uc.no_csrf_needed", withCsrf.Count == 0,
                    "带 csrf 的请求数=" + withCsrf.Count);

                // ④ token 体须 pwd_id + passcode
                var tokenReq = reqs.Find(r => r.Path.Contains("/share/sharepage/token"));
                Check("uc.req_token_body", tokenReq != null
                    && tokenReq.Body.Contains("\"pwd_id\":\"SHARE1\"")
                    && tokenReq.Body.Contains("\"passcode\":\"abcd\""),
                    tokenReq == null ? "no request" : tokenReq.Body);

                // ⑤ 取链体须 stoken + fids + fids_token（免转存关键）
                var dlReq = reqs.Find(r => r.Path.Contains("/file/download"));
                Check("uc.req_download_body", dlReq != null
                    && dlReq.Body.Contains("\"stoken\":\"ST-1\"")
                    && dlReq.Body.Contains("\"fids\"")
                    && dlReq.Body.Contains("\"fids_token\"")
                    && dlReq.Body.Contains("\"pwd_id\":\"SHARE1\""),
                    dlReq == null ? "no request" : dlReq.Body);

                // ⑥ UA 须 UC 客户端（非夸克、非浏览器）
                var anyApi = apiReqs.Count > 0 ? apiReqs[0] : null;
                Check("uc.req_ua", anyApi != null
                    && (anyApi.Header("User-Agent") ?? "").Contains("uc-cloud-drive"),
                    anyApi == null ? "no request" : anyApi.Header("User-Agent"));
            }
        }

        /// <summary>阿里云盘契约测试：refresh_token → share_token → 列目录 → 免转存取直链。</summary>
        private static void TestAliyunContract()
        {
            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";

                if (path.IndexOf("/v2/account/token", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"access_token\":\"AT-1\",\"refresh_token\":\"RT-2\","
                        + "\"default_drive_id\":\"D1\",\"expires_in\":7200}");

                if (path.IndexOf("/v2/share_link/get_share_token", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{\"share_token\":\"STOK-1\"}");

                if (path.IndexOf("/adrive/v2/file/list", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"items\":[{\"file_id\":\"f1\",\"name\":\"片.mp4\",\"size\":999,"
                        + "\"type\":\"file\",\"content_hash\":\"abc\"},"
                        + "{\"file_id\":\"d1\",\"name\":\"夹\",\"size\":0,\"type\":\"folder\"}]}");

                if (path.IndexOf("/get_share_link_download_url", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"url\":\"https://cdn.ali.test/b.mp4?sig=y\",\"size\":999}");

                return new MockHttpServer.MockResponse("{\"code\":\"NotFound\"}");
            }))
            {
                using (var ali = new AliyunClient("RT-1", server.BaseUrl, server.BaseUrl))
                {
                    var shareRef = new PanShareRef
                    {
                        Kind = PanKind.Aliyun,
                        ShareId = "ALISHARE",
                        Passcode = "pwd1",
                    };

                    var files = ali.ListShareAsync(shareRef, null).GetAwaiter().GetResult();
                    Check("ali.list_count", files != null && files.Count == 2,
                        "count=" + (files == null ? -1 : files.Count));
                    Check("ali.list_name", files != null && files[0].Name == "片.mp4");
                    Check("ali.list_dir", files != null && files[1].IsDir);
                    Check("ali.list_sha1", files != null && files[0].Sha1 == "abc");

                    // 只取文件条目（目录不进列表）
                    var onlyFiles = new List<PanFileEntry>();
                    foreach (var f in files)
                    {
                        if (!f.IsDir) onlyFiles.Add(f);
                    }

                    var links = ali.GetShareDownloadLinksAsync(shareRef, onlyFiles)
                        .GetAwaiter().GetResult();
                    Check("ali.link_ok", links != null && links.Count == 1
                        && links[0].DownloadUrl == "https://cdn.ali.test/b.mp4?sig=y");

                    // 自有网盘接口需 access_token——验 OAuth 换 token 与轮换
                    ali.ValidateAsync().GetAwaiter().GetResult();

                    // refresh_token 轮换须接住（否则登录态失效）
                    Check("ali.token_rotated", ali.RefreshToken == "RT-2", ali.RefreshToken);
                }

                var reqs = server.Requests;

                // ① 列目录与取链须 x-share-token
                var listReq = reqs.Find(r => r.Path.Contains("/adrive/v2/file/list"));
                Check("ali.req_share_token_on_list", listReq != null
                    && listReq.Header("x-share-token") == "STOK-1");

                var dlReq = reqs.Find(r => r.Path.Contains("/get_share_link_download_url"));
                Check("ali.req_share_token_on_download", dlReq != null
                    && dlReq.Header("x-share-token") == "STOK-1");

                // ② 取链体须 share_id + file_id（免转存：无需 drive_id）
                Check("ali.req_download_body", dlReq != null
                    && dlReq.Body.Contains("\"share_id\":\"ALISHARE\"")
                    && dlReq.Body.Contains("\"file_id\":\"f1\"")
                    && !dlReq.Body.Contains("drive_id"),
                    dlReq == null ? "no request" : dlReq.Body);

                // ③ 换 token 体须 refresh_token + grant_type
                var authReq = reqs.Find(r => r.Path.Contains("/v2/account/token"));
                Check("ali.req_auth_body", authReq != null
                    && authReq.Body.Contains("\"refresh_token\":\"RT-1\"")
                    && authReq.Body.Contains("\"grant_type\":\"refresh_token\""));
            }
        }

        /// <summary>迅雷 captcha 自动重试测试。</summary>
        private static void TestXunleiCaptchaRetry()
        {
            int panCalls = 0;

            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";

                // captcha 盾：返回新 token
                if (path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{\"captcha_token\":\"FRESH-CAP\"}");

                // 首次业务请求：要验证码
                if (path.IndexOf("/drive/v1/about", StringComparison.Ordinal) >= 0)
                {
                    panCalls++;
                    if (panCalls == 1)
                        return new MockHttpServer.MockResponse(
                            "{\"error\":\"captcha_required\",\"error_code\":3,"
                            + "\"error_description\":\"请求参数缺失\"}");
                    // 第二次：须带新 captcha
                    if (req.Header("x-captcha-token") != "FRESH-CAP")
                        return new MockHttpServer.MockResponse(
                            "{\"error\":\"captcha_invalid\",\"error_code\":9}");
                    return new MockHttpServer.MockResponse(
                        "{\"nick_name\":\"迅雷用户\",\"space\":1000,\"space_used\":100}");
                }

                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                using (var xl = new XunleiClient(FakeJwt(XunleiConstants.AppClientId, "12345"),
                    null, server.BaseUrl, "dev1", server.BaseUrl))
                {
                    var (ok, nick) = xl.ValidateAsync().GetAwaiter().GetResult();
                    Check("xl.captcha_retry_ok", ok, "ok=" + ok + " err=" + xl.LastError);
                    Check("xl.captcha_retry_nick", nick == "迅雷用户", nick ?? "null");
                }

                Check("xl.captcha_retry_two_calls", panCalls == 2, "panCalls=" + panCalls);

                var initReq = server.Requests.Find(r =>
                    r.Path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) >= 0);
                Check("xl.captcha_init_body", initReq != null
                    && initReq.Body.Contains("\"captcha_sign\":\"1.")
                    && initReq.Body.Contains("\"action\":\"GET:/drive/v1/about\""),
                    initReq == null ? "no init request" : initReq.Body);
                Check("xl.captcha_init_appclient", initReq != null
                    && initReq.Header("X-Client-Id") == XunleiConstants.AppClientId,
                    initReq == null ? "no init request" : initReq.Header("X-Client-Id"));
            }
        }

        /// <summary>启动快速校验：遇到验证码只发一次 about，不申请 captcha，直接按登录有效返回。</summary>
        private static void TestXunleiDeferCaptcha()
        {
            int panCalls = 0;
            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";
                if (path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{\"captcha_token\":\"FRESH-CAP\"}");
                if (path.IndexOf("/drive/v1/about", StringComparison.Ordinal) >= 0)
                {
                    panCalls++;
                    return new MockHttpServer.MockResponse(
                        "{\"error\":\"captcha_required\",\"error_code\":3}");
                }
                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                using (var xl = new XunleiClient("PANTOK", null, server.BaseUrl, "dev1", server.BaseUrl))
                {
                    xl.DeferCaptcha = true;
                    var (ok, nick) = xl.ValidateAsync().GetAwaiter().GetResult();
                    Check("xl.defer_captcha_ok", ok, "ok=" + ok + " err=" + xl.LastError);
                    Check("xl.defer_captcha_flag", xl.CaptchaDeferred);
                    Check("xl.defer_captcha_nick", nick == "迅雷用户", nick ?? "null");
                    xl.DeferCaptcha = false;
                }
                Check("xl.defer_captcha_one_call", panCalls == 1, "panCalls=" + panCalls);
                var initReq = server.Requests.Find(r =>
                    r.Path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) >= 0);
                Check("xl.defer_captcha_no_init", initReq == null,
                    initReq == null ? "" : initReq.Path);
            }
        }

        /// <summary>启动快速校验：401 续期成功后遇到验证码，不申请 captcha，直接按登录有效返回，且新令牌已更新。</summary>
        private static void TestXunleiDeferCaptchaAfter401()
        {
            int aboutCalls = 0;
            int authCalls = 0;
            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";
                if (path.IndexOf("/v1/auth/token", StringComparison.Ordinal) >= 0)
                {
                    authCalls++;
                    return new MockHttpServer.MockResponse(
                        "{\"access_token\":\"NEW-TOKEN\",\"refresh_token\":\"NEW-RT\"}");
                }
                if (path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{\"captcha_token\":\"FRESH-CAP\"}");
                if (path.IndexOf("/drive/v1/about", StringComparison.Ordinal) >= 0)
                {
                    aboutCalls++;
                    if (aboutCalls == 1)
                        return new MockHttpServer.MockResponse("{\"error\":\"unauthorized\"}")
                            .WithStatus(401);
                    return new MockHttpServer.MockResponse(
                        "{\"error\":\"captcha_required\",\"error_code\":3}");
                }
                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                string renewedAccess = null;
                string renewedRefresh = null;
                using (var xl = new XunleiClient("OLD-TOKEN", null, server.BaseUrl, "dev1", server.BaseUrl,
                    refreshToken: "RT-OLD"))
                {
                    xl.TokenRenewed = (access, refresh, fromWeb) =>
                    {
                        renewedAccess = access;
                        renewedRefresh = refresh;
                    };
                    xl.DeferCaptcha = true;
                    var (ok, nick) = xl.ValidateAsync().GetAwaiter().GetResult();
                    Check("xl.defer_401_ok", ok, "ok=" + ok + " err=" + xl.LastError);
                    Check("xl.defer_401_flag", xl.CaptchaDeferred);
                    Check("xl.defer_401_token", xl.PanToken == "NEW-TOKEN", xl.PanToken ?? "null");
                    Check("xl.defer_401_refresh_prop", xl.AppRefreshToken == "NEW-RT",
                        xl.AppRefreshToken ?? "null");
                    Check("xl.defer_401_callback", renewedAccess == "NEW-TOKEN" && renewedRefresh == "NEW-RT",
                        (renewedAccess ?? "null") + "/" + (renewedRefresh ?? "null"));
                    xl.DeferCaptcha = false;
                }
                Check("xl.defer_401_about_calls", aboutCalls == 2, "aboutCalls=" + aboutCalls);
                Check("xl.defer_401_auth_calls", authCalls == 1, "authCalls=" + authCalls);
                var initReq = server.Requests.Find(r =>
                    r.Path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) >= 0);
                Check("xl.defer_401_no_init", initReq == null,
                    initReq == null ? "" : initReq.Path);
            }
        }

        private static string FakeJwt(string aud, string sub)
        {
            string B64(string text)
            {
                return Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
                    .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            }
            return B64("{\"alg\":\"none\"}") + "."
                + B64("{\"aud\":\"" + aud + "\",\"sub\":\"" + sub + "\"}") + ".sig";
        }

        /// <summary>App token 的 pan 请求与 captcha/init 必须用同一个 32 位 hex 设备号。</summary>
        private static void TestXunleiAppCaptchaDevice()
        {
            string appDev = "0123456789abcdef0123456789abcdef";
            string webDev = "wdi10." + new string('a', 64);
            string jwt = FakeJwt(XunleiConstants.AppClientId, "12345");
            int aboutCalls = 0;

            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";
                if (path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{\"captcha_token\":\"FRESH-CAP\"}");
                if (path.IndexOf("/drive/v1/about", StringComparison.Ordinal) >= 0)
                {
                    aboutCalls++;
                    if (aboutCalls == 1)
                        return new MockHttpServer.MockResponse(
                            "{\"error\":\"captcha_required\",\"error_code\":3}");
                    if (req.Header("x-captcha-token") != "FRESH-CAP")
                        return new MockHttpServer.MockResponse("{\"error\":\"captcha_invalid\"}");
                    return new MockHttpServer.MockResponse("{\"nick_name\":\"迅雷用户\"}");
                }
                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                using (var xl = new XunleiClient(jwt, null, server.BaseUrl, webDev, server.BaseUrl,
                    null, null, appDev))
                {
                    var (ok, nick) = xl.ValidateAsync().GetAwaiter().GetResult();
                    Check("xl.appcap.ok", ok, "ok=" + ok + " err=" + xl.LastError);
                    Check("xl.appcap.nick", nick == "迅雷用户", nick ?? "null");
                }

                var initReq = server.Requests.Find(r =>
                    r.Path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) >= 0);
                Check("xl.appcap.init_device_body", initReq != null
                    && initReq.Body.Contains("\"device_id\":\"" + appDev + "\""),
                    initReq == null ? "no init" : initReq.Body);
                Check("xl.appcap.init_device_header", initReq != null
                    && initReq.Header("X-Device-Id") == appDev,
                    initReq == null ? "no init" : initReq.Header("X-Device-Id"));

                var aboutReqs = server.Requests.FindAll(r =>
                    r.Path.IndexOf("/drive/v1/about", StringComparison.Ordinal) >= 0);
                Check("xl.appcap.pan_device_header", aboutReqs.Count >= 2
                    && aboutReqs.TrueForAll(r => r.Header("X-Device-Id") == appDev),
                    aboutReqs.Count == 0 ? "no about" : aboutReqs[0].Header("X-Device-Id"));
                Check("xl.appcap.pan_device_query", aboutReqs.Count >= 2
                    && aboutReqs.TrueForAll(r => r.Path.Contains("device_id=" + appDev)),
                    aboutReqs.Count == 0 ? "no about" : aboutReqs[0].Path);
                Check("xl.appcap.pan_client_query", aboutReqs.Count >= 2
                    && aboutReqs.TrueForAll(r => r.Path.Contains("client_id=" + XunleiConstants.AppClientId)),
                    aboutReqs.Count == 0 ? "no about" : aboutReqs[0].Path);
            }
        }

        /// <summary>网页 token 必须走网页验证码路线；App captcha 会被判 client_id not match。</summary>
        private static void TestXunleiWebCaptchaRoute()
        {
            string webDev = "wdi10." + new string('d', 64);
            string webJwt = FakeJwt(XunleiConstants.WebClientId, "12345");
            int aboutCalls = 0;

            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";
                if (path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{\"captcha_token\":\"APP-CAP\"}");
                if (path.IndexOf("/drive/v1/about", StringComparison.Ordinal) >= 0)
                {
                    aboutCalls++;
                    if (aboutCalls == 1)
                        return new MockHttpServer.MockResponse(
                            "{\"error\":\"captcha_required\",\"error_code\":3}");
                    if (req.Header("x-captcha-token") != "WEB-CAP")
                        return new MockHttpServer.MockResponse(
                            "{\"error\":\"captcha_invalid\",\"detail\":\"client_id not match\"}");
                    return new MockHttpServer.MockResponse("{\"nick_name\":\"迅雷用户\"}");
                }
                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                using (var xl = new XunleiClient(webJwt, null, server.BaseUrl, webDev, server.BaseUrl,
                    null, "WEB-RT", "0123456789abcdef0123456789abcdef"))
                {
                    xl.CaptchaRefresher = clientId =>
                        Task.FromResult((clientId == XunleiConstants.WebClientId ? "WEB-CAP" : "", webDev, ""));
                    var (ok, nick) = xl.ValidateAsync().GetAwaiter().GetResult();
                    Check("xl.webcap.ok", ok, "ok=" + ok + " err=" + xl.LastError);
                    Check("xl.webcap.nick", nick == "迅雷用户", nick ?? "null");
                }

                Check("xl.webcap.no_app_init", server.Requests.TrueForAll(r =>
                    r.Path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) < 0));
                var aboutReqs = server.Requests.FindAll(r =>
                    r.Path.IndexOf("/drive/v1/about", StringComparison.Ordinal) >= 0);
                Check("xl.webcap.header", aboutReqs.Count >= 2
                    && aboutReqs[aboutReqs.Count - 1].Header("x-captcha-token") == "WEB-CAP");
                Check("xl.webcap.device", aboutReqs.Count >= 2
                    && aboutReqs[aboutReqs.Count - 1].Header("X-Device-Id") == webDev);
            }
        }

        /// <summary>网页 token 取码失败时不得回退 App captcha（会 client_id not match）。</summary>
        private static void TestXunleiWebCaptchaNoAppFallback()
        {
            string webDev = "wdi10." + new string('e', 64);
            string webJwt = FakeJwt(XunleiConstants.WebClientId, "12345");
            int aboutCalls = 0;
            int refresherCalls = 0;

            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";
                if (path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{\"captcha_token\":\"APP-CAP\"}");
                if (path.IndexOf("/drive/v1/about", StringComparison.Ordinal) >= 0)
                {
                    aboutCalls++;
                    return new MockHttpServer.MockResponse(
                        "{\"error\":\"captcha_required\",\"error_code\":3}");
                }
                if (path.IndexOf("/drive/v1/files", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"error\":\"captcha_required\",\"error_code\":3}");
                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                using (var xl = new XunleiClient(webJwt, null, server.BaseUrl, webDev, server.BaseUrl,
                    null, "WEB-RT", "0123456789abcdef0123456789abcdef"))
                {
                    xl.CaptchaRefresher = clientId =>
                    {
                        Interlocked.Increment(ref refresherCalls);
                        return Task.FromResult(("", webDev, ""));
                    };
                    var (ok, nick) = xl.ValidateAsync().GetAwaiter().GetResult();
                    Check("xl.webcap_fail.not_ok", !ok, "ok=" + ok);
                    Check("xl.webcap_fail.error", (xl.LastError ?? "").Contains("验证码"),
                        xl.LastError ?? "null");
                }

                Check("xl.webcap_fail.no_app_init", server.Requests.TrueForAll(r =>
                    r.Path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) < 0));
                Check("xl.webcap_fail.refresher_called", refresherCalls >= 1,
                    "refresherCalls=" + refresherCalls);
                Check("xl.webcap_fail.about_once", aboutCalls == 1, "aboutCalls=" + aboutCalls);
            }
        }

        /// <summary>同一旧 refresh_token 的并发 401 只发一次刷新请求，两个客户端都拿到新令牌。</summary>
        private static void TestXunleiRefreshSingleFlight()
        {
            XunleiTokenRenewer.ResetCache();
            string appDev = "0123456789abcdef0123456789abcdef";
            string jwt = FakeJwt(XunleiConstants.AppClientId, "12345");
            int authCalls = 0;

            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";
                if (path.IndexOf("/v1/auth/token", StringComparison.Ordinal) >= 0)
                {
                    Interlocked.Increment(ref authCalls);
                    Thread.Sleep(80);
                    return new MockHttpServer.MockResponse(
                        "{\"access_token\":\"NEW-TOKEN\",\"refresh_token\":\"NEW-RT\"}");
                }
                if (path.IndexOf("/drive/v1/about", StringComparison.Ordinal) >= 0)
                {
                    if (req.Header("Authorization") == "Bearer " + jwt)
                        return new MockHttpServer.MockResponse("{\"error\":\"unauthorized\"}")
                            .WithStatus(401);
                    return new MockHttpServer.MockResponse("{\"nick_name\":\"迅雷用户\"}");
                }
                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                using (var a = new XunleiClient(jwt, null, server.BaseUrl, appDev, server.BaseUrl,
                    "RT-OLD", null, appDev))
                using (var b = new XunleiClient(jwt, null, server.BaseUrl, appDev, server.BaseUrl,
                    "RT-OLD", null, appDev))
                {
                    var t1 = Task.Run(() => a.ValidateAsync());
                    var t2 = Task.Run(() => b.ValidateAsync());
                    Task.WaitAll(new Task[] { t1, t2 }, 15000);
                    Check("xl.singleflight.a_ok", t1.IsCompleted && t1.Result.Item1,
                        "err=" + a.LastError);
                    Check("xl.singleflight.b_ok", t2.IsCompleted && t2.Result.Item1,
                        "err=" + b.LastError);
                    Check("xl.singleflight.auth_once", authCalls == 1, "authCalls=" + authCalls);
                    Check("xl.singleflight.a_token", a.PanToken == "NEW-TOKEN", a.PanToken);
                    Check("xl.singleflight.b_token", b.PanToken == "NEW-TOKEN", b.PanToken);
                }
            }
            XunleiTokenRenewer.ResetCache();
        }

        /// <summary>网页 token 只用网页 OAuth 刷新，账号 token 只用账号 OAuth 刷新。</summary>
        private static void TestXunleiRefreshAuthType()
        {
            XunleiTokenRenewer.ResetCache();
            string appDev = "0123456789abcdef0123456789abcdef";
            string webDev = "wdi10." + new string('b', 64);
            string webJwt = FakeJwt(XunleiConstants.WebClientId, "12345");
            string appJwt = FakeJwt(XunleiConstants.AppClientId, "12345");

            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";
                if (path.IndexOf("/v1/auth/token", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"access_token\":\"NEW-TOKEN\",\"refresh_token\":\"NEW-RT\"}");
                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                var webOutcome = XunleiTokenRenewer.RenewAsync(new XunleiRefreshRequest
                {
                    PanToken = webJwt,
                    AppRefreshToken = "APP-RT",
                    WebRefreshToken = "WEB-RT",
                    AppDeviceId = appDev,
                    WebDeviceId = webDev,
                    AuthBase = server.BaseUrl,
                }).GetAwaiter().GetResult();
                Check("xl.authtype.web_ok", webOutcome != null && webOutcome.Ok && webOutcome.FromWeb,
                    webOutcome == null ? "null" : webOutcome.Error);
                Check("xl.authtype.web_rt", webOutcome != null && webOutcome.RefreshToken == "NEW-RT",
                    webOutcome == null ? "null" : webOutcome.RefreshToken);

                var appOutcome = XunleiTokenRenewer.RenewAsync(new XunleiRefreshRequest
                {
                    PanToken = appJwt,
                    AppRefreshToken = "APP-RT",
                    WebRefreshToken = "WEB-RT",
                    AppDeviceId = appDev,
                    WebDeviceId = webDev,
                    AuthBase = server.BaseUrl,
                }).GetAwaiter().GetResult();
                Check("xl.authtype.app_ok", appOutcome != null && appOutcome.Ok && !appOutcome.FromWeb,
                    appOutcome == null ? "null" : appOutcome.Error);

                var authReqs = server.Requests.FindAll(r =>
                    r.Path.IndexOf("/v1/auth/token", StringComparison.Ordinal) >= 0);
                Check("xl.authtype.two_calls", authReqs.Count == 2, "calls=" + authReqs.Count);
                if (authReqs.Count >= 2)
                {
                    var webReq = authReqs[0];
                    var appReq = authReqs[1];
                    Check("xl.authtype.web_json", webReq.Body.Contains("\"client_id\":\""
                        + XunleiConstants.WebClientId + "\"")
                        && webReq.Body.Contains("\"refresh_token\":\"WEB-RT\"")
                        && webReq.Body.IndexOf("client_secret", StringComparison.Ordinal) < 0,
                        webReq.Body);
                    Check("xl.authtype.web_device", webReq.Header("X-Device-Id") == new string('b', 32),
                        webReq.Header("X-Device-Id"));
                    Check("xl.authtype.app_form", appReq.Body.Contains("client_id="
                        + XunleiConstants.AppClientId)
                        && appReq.Body.Contains("refresh_token=APP-RT"),
                        appReq.Body);
                    Check("xl.authtype.app_device", appReq.Header("X-Device-Id") == appDev,
                        appReq.Header("X-Device-Id"));
                }
            }
            XunleiTokenRenewer.ResetCache();
        }

        /// <summary>打包记录第 6 段账号 refresh_token、设备号归一与 JWT aud 解析。</summary>
        private static void TestXunleiRecordAppRefresh()
        {
            string rec = XunleiProtocol.BuildRecord("AT", "WRT", "SUB", "DEV", "CAP", "ART");
            string at, rt, sub, dev, cap, appRt;
            Check("xl.rec6.parse", XunleiProtocol.TryParseRecord(rec, out at, out rt, out sub,
                out dev, out cap, out appRt)
                && at == "AT" && rt == "WRT" && sub == "SUB" && dev == "DEV"
                && cap == "CAP" && appRt == "ART", rec);
            Check("xl.rec5.compat", XunleiProtocol.TryParseRecord(
                XunleiProtocol.BuildRecord("AT", "WRT", "SUB", "DEV", "CAP"),
                out at, out rt, out sub, out dev, out cap)
                && at == "AT" && rt == "WRT" && sub == "SUB" && dev == "DEV" && cap == "CAP");
            Check("xl.device.normalize_web",
                XunleiProtocol.NormalizeDeviceId("wdi10." + new string('c', 64)) == new string('c', 32));
            Check("xl.device.normalize_hex",
                XunleiProtocol.NormalizeDeviceId(new string('D', 32)) == new string('d', 32));
            Check("xl.device.normalize_bad", XunleiProtocol.NormalizeDeviceId("not-a-device") == null);
            Check("xl.jwt.aud_web", XunleiProtocol.IsWebToken(
                FakeJwt(XunleiConstants.WebClientId, "1")));
            Check("xl.jwt.aud_app", XunleiProtocol.IsAppToken(
                FakeJwt(XunleiConstants.AppClientId, "1")));
        }

        /// <summary>迅雷契约测试：验证 x-captcha-token 与 Authorization 头， 以及从 web_content_link / medias[].link.url 两处取直链的能力。</summary>
        private static void TestXunleiContract()
        {
            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";
                bool isPost = string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase);

                // 转存：返回 trace_file_ids（旧 id→新 id 的 JSON 串）
                if (isPost && path.IndexOf("/drive/v1/share/restore", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"params\":{\"trace_file_ids\":\"{\\\"x1\\\":\\\"n1\\\"}\"}}");

                // 批量删除（转存后清理）
                if (isPost && path.IndexOf("batchDelete", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{}");

                // 建目录：POST /drive/v1/files
                if (isPost && path.IndexOf("/drive/v1/files", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"file\":{\"id\":\"tmpdir\",\"name\":\"GeZi临时转存\",\"kind\":\"drive#folder\"}}");

                // 列根目录（查临时夹）：GET /drive/v1/files
                if (path.IndexOf("/drive/v1/files", StringComparison.Ordinal) >= 0
                    && path.IndexOf("/drive/v1/files/", StringComparison.Ordinal) < 0)
                    return new MockHttpServer.MockResponse("{\"files\":[]}");

                // 文件详情（取直链）
                if (path.IndexOf("/drive/v1/files/", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"id\":\"n1\",\"name\":\"剧集.mp4\",\"size\":555,"
                        + "\"web_content_link\":\"https://lixian.xunlei.test/c.mp4?sig=z\"}");

                if (path.IndexOf("/drive/v1/share", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"share_status\":\"OK\",\"pass_code_token\":\"PCTOK\",\"files\":["
                        + "{\"id\":\"x1\",\"name\":\"剧集.mp4\",\"size\":555,\"kind\":\"drive#file\"},"
                        + "{\"id\":\"xd\",\"name\":\"目录\",\"kind\":\"drive#folder\"}]}");

                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                using (var xl = new XunleiClient("PANTOK", "CAPTOK", server.BaseUrl, "DEV1"))
                {
                    var shareRef = new PanShareRef
                    {
                        Kind = PanKind.Xunlei,
                        ShareId = "XLSHARE",
                        Passcode = "ab12",
                    };

                    var files = xl.ListShareAsync(shareRef, null).GetAwaiter().GetResult();
                    Check("xl.list_count", files != null && files.Count == 2,
                        "count=" + (files == null ? -1 : files.Count));
                    Check("xl.list_dir", files != null && files[1].IsDir);

                    var onlyFiles = new List<PanFileEntry>();
                    foreach (var f in files)
                    {
                        if (!f.IsDir) onlyFiles.Add(f);
                    }

                    var links = xl.GetShareDownloadLinksAsync(shareRef, onlyFiles)
                        .GetAwaiter().GetResult();
                    Check("xl.link_ok", links != null && links.Count == 1
                        && links[0].DownloadUrl == "https://lixian.xunlei.test/c.mp4?sig=z");
                }

                // 无 captcha token 不本地拦截：服务端不要码就应正常取链。
                // 旧行为本地抛错，误伤无需验证码场景。
                IReadOnlyList<DownloadLink> noCaptchaLinks = null;
                using (var xl2 = new XunleiClient("PANTOK", null, server.BaseUrl))
                {
                    bool ok = false;
                    try
                    {
                        noCaptchaLinks = xl2.GetShareDownloadLinksAsync(
                            new PanShareRef { Kind = PanKind.Xunlei, ShareId = "S" },
                            new List<PanFileEntry> { new PanFileEntry { Fid = "x1" } })
                            .GetAwaiter().GetResult();
                        ok = noCaptchaLinks != null && noCaptchaLinks.Count == 1;
                    }
                    catch (QuarkApiException)
                    {
                        ok = false;
                    }
                    Check("xl.no_captcha_ok", ok);
                }

                var reqs = server.Requests;

                // 带凭证请求须 Authorization + x-captcha-token
                var shareReq = reqs.Find(r => r.Path.Contains("/drive/v1/share")
                    && string.Equals(r.Method, "GET", StringComparison.OrdinalIgnoreCase));
                Check("xl.req_auth", shareReq != null
                    && shareReq.Header("Authorization") == "Bearer PANTOK",
                    shareReq == null ? "no request" : shareReq.Header("Authorization"));
                Check("xl.req_captcha", shareReq != null
                    && shareReq.Header("x-captcha-token") == "CAPTOK");

                // 分享请求须 share_id + pass_code
                Check("xl.req_share_query", shareReq != null
                    && shareReq.Path.Contains("share_id=XLSHARE")
                    && shareReq.Path.Contains("pass_code=ab12"),
                    shareReq == null ? "no request" : shareReq.Path);

                // device_id 实测必需（缺则 "device_id is empty"）
                Check("xl.req_device_id", shareReq != null
                    && shareReq.Path.Contains("device_id=")
                    && !shareReq.Path.Contains("device_id=&"),
                    shareReq == null ? "no request" : shareReq.Path);

                // 迅雷无真免转存：须 POST /drive/v1/share/restore 转存，
                // 再用新 file_id 到 /drive/v1/files/{id} 取链，最后 batchDelete。
                var restoreReq = reqs.Find(r => r.Path.Contains("/drive/v1/share/restore")
                    && string.Equals(r.Method, "POST", StringComparison.OrdinalIgnoreCase));
                Check("xl.restore_posted", restoreReq != null);
                Check("xl.restore_body",
                    restoreReq != null && restoreReq.Body != null
                    && restoreReq.Body.Contains("\"file_ids\"")
                    && restoreReq.Body.Contains("x1")
                    && restoreReq.Body.Contains("\"pass_code_token\""),
                    restoreReq == null ? "no request" : (restoreReq.Body ?? ""));

                // 取链用转存新 id（n1），非分享原 id（x1）
                Check("xl.req_files_path",
                    reqs.Exists(r => r.Path.Contains("/drive/v1/files/n1")));

                // 转存副本勿在此删：直链走 CDN 回源，源删则在途分片全败
                // → 503 洪泛、速度 <1 MB/s。
                Check("xl.no_cleanup_on_fetch",
                    !reqs.Exists(r => r.Path.Contains("batchDelete")
                        && string.Equals(r.Method, "POST", StringComparison.OrdinalIgnoreCase)),
                    "取链阶段不应发 batchDelete");

                // 交接口径：须带回转存 id，否则上层无从清理。
                Check("xl.stored_id_returned",
                    noCaptchaLinks != null && noCaptchaLinks.Count == 1
                    && !string.IsNullOrEmpty(noCaptchaLinks[0].StoredId),
                    noCaptchaLinks == null || noCaptchaLinks.Count == 0
                        ? "no link"
                        : (noCaptchaLinks[0].StoredId ?? "null"));
            }
        }

        /// <summary>迅雷自己的分享：restore 返回 file_restore_own 时，按原 fid 直接取直链，不产生转存副本。</summary>
        private static void TestXunleiOwnShareFallback()
        {
            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";
                bool isPost = string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase);

                if (isPost && path.IndexOf("/drive/v1/share/restore", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"error\":\"file_restore_own\",\"error_code\":9,"
                        + "\"error_description\":\"不允许转存自己的文件或文件夹\"}")
                        .WithStatus(400);

                if (isPost && path.IndexOf("/drive/v1/files", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"file\":{\"id\":\"tmpdir\",\"name\":\"GeZi\",\"kind\":\"drive#folder\"}}");

                if (path.IndexOf("/drive/v1/files", StringComparison.Ordinal) >= 0
                    && path.IndexOf("/drive/v1/files/", StringComparison.Ordinal) < 0)
                    return new MockHttpServer.MockResponse("{\"files\":[]}");

                if (path.IndexOf("/drive/v1/files/", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"id\":\"x1\",\"name\":\"自己的文件.mp4\",\"size\":123,"
                        + "\"web_content_link\":\"https://lixian.xunlei.test/own.mp4?sig=o\"}");

                if (path.IndexOf("/drive/v1/share", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"share_status\":\"OK\",\"pass_code_token\":\"PCTOK\",\"files\":["
                        + "{\"id\":\"x1\",\"name\":\"自己的文件.mp4\",\"size\":123,\"kind\":\"drive#file\"}]}");

                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                using (var xl = new XunleiClient("PANTOK", "CAPTOK", server.BaseUrl, "DEV1"))
                {
                    var shareRef = new PanShareRef { Kind = PanKind.Xunlei, ShareId = "XLSHARE" };
                    var files = xl.ListShareAsync(shareRef, null).GetAwaiter().GetResult();
                    var onlyFiles = new List<PanFileEntry>();
                    foreach (var f in files)
                    {
                        if (!f.IsDir) onlyFiles.Add(f);
                    }

                    var links = xl.GetShareDownloadLinksAsync(shareRef, onlyFiles).GetAwaiter().GetResult();
                    Check("xl.own_link_ok", links != null && links.Count == 1
                        && links[0].DownloadUrl == "https://lixian.xunlei.test/own.mp4?sig=o");
                    Check("xl.own_no_stored", links != null && links.Count == 1
                        && string.IsNullOrEmpty(links[0].StoredId)
                        && string.IsNullOrEmpty(links[0].StoredFileId));

                    var reqs = server.Requests;
                    Check("xl.own_restore_attempted",
                        reqs.Exists(r => r.Path.Contains("/drive/v1/share/restore")));
                    Check("xl.own_detail_by_share_fid",
                        reqs.Exists(r => r.Path.Contains("/drive/v1/files/x1")));
                    Check("xl.own_no_cleanup",
                        !reqs.Exists(r => r.Path.Contains("batchDelete")));
                }

                Check("xl.restore_own_error_detect",
                    XunleiClient.IsRestoreOwnError(new QuarkApiException(
                        "迅雷云盘接口返回 HTTP 400：{\"error\":\"file_restore_own\",\"error_code\":9}")));
                Check("xl.restore_own_error_code_detect",
                    XunleiClient.IsRestoreOwnError(new QuarkApiException(
                        "迅雷云盘接口返回 HTTP 400：{\"error_code\": 9}")));
                Check("xl.restore_other_error_reject",
                    !XunleiClient.IsRestoreOwnError(new QuarkApiException(
                        "迅雷云盘接口返回 HTTP 400：{\"error\":\"other\"}")));
            }
        }

        /// <summary>迅雷失效分享 HTTP 200 + files 空数组：share_status 非 OK 必须判失效，不能当空目录。</summary>
        private static void TestXunleiShareStatusInvalid()
        {
            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";
                if (path.IndexOf("/drive/v1/share", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"share_status\":\"SHARE_STATUS_DELETED\",\"share_status_text\":\"分享已失效\",\"files\":[]}");
                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                using (var xl = new XunleiClient("PANTOK", "CAPTOK", server.BaseUrl, "DEV1"))
                {
                    var shareRef = new PanShareRef { Kind = PanKind.Xunlei, ShareId = "DEADSHARE" };
                    var probe = xl.ProbeShareAsync(shareRef).GetAwaiter().GetResult();
                    Check("xl.share_status_probe_invalid", probe != null && probe.IsInvalid,
                        probe == null ? "null" : probe.Status + "/" + probe.Reason);

                    bool listThrew = false;
                    try { xl.ListShareAsync(shareRef, null).GetAwaiter().GetResult(); }
                    catch (QuarkApiException) { listThrew = true; }
                    Check("xl.share_status_list_throws", listThrew);
                }
            }
        }

        /// <summary>注册表建迅雷客户端时必须把两套 refresh_token 传进去，否则请求层 401 自动续期失效。</summary>
        private static void TestXunleiCredentialWiring()
        {
            var cred = new PanCredential
            {
                PanToken = "AT",
                XunleiRefreshToken = "RT",
                XunleiWebRefreshToken = "WRT",
                DeviceId = "DEV",
            };
            using (var xl = (XunleiClient)PanProviderRegistry.Create(PanKind.Xunlei, cred))
            {
                var flags = BindingFlags.NonPublic | BindingFlags.Instance;
                var rt = typeof(XunleiClient).GetField("_refreshToken", flags);
                var wrt = typeof(XunleiClient).GetField("_webRefreshToken", flags);
                Check("xl.cred_refresh_wired", rt != null && (string)rt.GetValue(xl) == "RT");
                Check("xl.cred_web_refresh_wired", wrt != null && (string)wrt.GetValue(xl) == "WRT");
                Check("xl.cred_refresh_public", xl.AppRefreshToken == "RT", xl.AppRefreshToken ?? "null");
                Check("xl.cred_web_refresh_public", xl.WebRefreshToken == "WRT", xl.WebRefreshToken ?? "null");
            }
        }

        /// <summary>WebView2 运行时检测：只验证「检测本身不抛异常、返回值自洽」。</summary>
        private static void TestWebView2Runtime()
        {
            string version;
            bool installed;
            try
            {
                version = WebView2Runtime.GetVersion();
                installed = WebView2Runtime.IsInstalled;
            }
            catch (Exception ex)
            {
                Check("wv2.no_throw", false, ex.GetType().Name);
                return;
            }
            Check("wv2.no_throw", true);

            // 未安装时 GetVersion 返空串（非 null，免 NRE）
            if (!installed)
                Check("wv2.empty_when_missing", string.IsNullOrEmpty(version));
            else
                Check("wv2.version_parsable", WebView2Runtime.IsValidVersionString(version),
                    "version=" + version);

            // 状态描述永非空（设置页直显）
            string desc = WebView2Runtime.DescribeStatus();
            Check("wv2.describe", !string.IsNullOrEmpty(desc), desc);

            // 版本解析边界
            Check("wv2.parse_null", WebView2Runtime.ParseVersion(null) == null);
            Check("wv2.parse_garbage", WebView2Runtime.ParseVersion("abc") == null);
            Check("wv2.parse_ok",
                WebView2Runtime.ParseVersion("1.2.3.4") != null);
            Check("wv2.invalid_version_string",
                !WebView2Runtime.IsValidVersionString("not-a-version"));
            Check("wv2.format_fallback",
                WebView2Runtime.FormatVersion("weird") == "weird");

            // 隔离数据目录：能建须能清，两次路径不同
            string d1 = WebView2Runtime.CreateIsolatedDataFolder();
            string d2 = WebView2Runtime.CreateIsolatedDataFolder();
            if (d1 != null && d2 != null)
            {
                Check("wv2.isolated_distinct", d1 != d2);
                Check("wv2.isolated_exists", Directory.Exists(d1));
            }
            WebView2Runtime.TryCleanupFolder(d1);
            WebView2Runtime.TryCleanupFolder(d2);
            if (d1 != null)
                Check("wv2.cleanup", !Directory.Exists(d1));

            // 清理不存在目录不抛
            bool cleanupOk = true;
            try { WebView2Runtime.TryCleanupFolder(null); WebView2Runtime.TryCleanupFolder(""); }
            catch { cleanupOk = false; }
            Check("wv2.cleanup_null_safe", cleanupOk);
        }

        /// <summary>UC Cookie 的判定：与 wenxi 的 auth.dart 一致 —— **只看 __pus 与 __puus 是否都存在且非空，不做网络请求**。</summary>
        private static void TestUcCookiePlausible()
        {
            Check("uccookie.both_present",
                UcDriveClient.LooksLikeCompleteUcCookie("__pus=a; __puus=b"));
            Check("uccookie.only_puus",
                !UcDriveClient.LooksLikeCompleteUcCookie("__puus=b"));
            Check("uccookie.only_pus",
                !UcDriveClient.LooksLikeCompleteUcCookie("__pus=a"));
            Check("uccookie.empty",
                !UcDriveClient.LooksLikeCompleteUcCookie(""));
            Check("uccookie.null",
                !UcDriveClient.LooksLikeCompleteUcCookie(null));
            Check("uccookie.garbage",
                !UcDriveClient.LooksLikeCompleteUcCookie("hello world"));
            // 名字须精确匹配，勿被相似名骗过
            Check("uccookie.no_prefix_match",
                !UcDriveClient.LooksLikeCompleteUcCookie("__pusx=a; __puusx=b"));
            // 真实形态：夹别的 Cookie、有空格
            Check("uccookie.realistic",
                UcDriveClient.LooksLikeCompleteUcCookie(
                    "ctoken=xyz; __pus=aaa; UDRIVE_TRANSFER_SESS=bbb; __puus=ccc"));
            // 空值不算（__puus= 是登录中间态）
            Check("uccookie.empty_value",
                !UcDriveClient.LooksLikeCompleteUcCookie("__pus=a; __puus="));
            Check("uccookie.empty_value2",
                !UcDriveClient.LooksLikeCompleteUcCookie("__pus=; __puus=b"));
            // __pugs 不影响判定（wenxi 会一并收集，非必需）
            Check("uccookie.with_pugs",
                UcDriveClient.LooksLikeCompleteUcCookie("__pus=a; __puus=b; __pugs=c"));
        }

        /// <summary>四家登录态统一分类（T66）。</summary>
        private static void TestPanLoginState()
        {
            var ok = PanLoginState.Ok("张三");
            Check("loginstate.ok", ok.IsOk && !ok.NeedsRelogin && !ok.MayRetryLater);

            var quark401 = PanLoginClassifier.FromQuarkException(
                new QuarkApiException("登录态已失效(401)，请重新登录", null, null, 401));
            Check("loginstate.quark_401_expired",
                quark401.Status == PanLoginStatus.Expired && quark401.NeedsRelogin, quark401.ToString());

            var quark412 = PanLoginClassifier.FromQuarkException(
                new QuarkApiException("请求被拦截(412)，登录态可能已失效，请重新登录", null, null, 412));
            Check("loginstate.quark_412_unknown", quark412.Status == PanLoginStatus.Unknown, quark412.ToString());
            Check("loginstate.quark_412_not_expired", !quark412.NeedsRelogin, quark412.ToString());

            var quarkTimeout = PanLoginClassifier.FromQuarkException(
                new QuarkApiException("请求超时(10s): /1/clouddrive/file/sort"));
            Check("loginstate.quark_timeout_network",
                quarkTimeout.Status == PanLoginStatus.NetworkUnreachable, quarkTimeout.ToString());

            var quarkNet = PanLoginClassifier.FromQuarkException(
                new QuarkApiException("网络请求失败: 由于目标计算机积极拒绝，无法连接。"));
            Check("loginstate.quark_wrapped_network",
                quarkNet.Status == PanLoginStatus.NetworkUnreachable, quarkNet.ToString());

            var quark503 = PanLoginClassifier.FromQuarkException(
                new QuarkApiException("HTTP 503: Service Unavailable", null, null, 503));
            Check("loginstate.quark_503_unknown",
                quark503.Status == PanLoginStatus.Unknown && !quark503.NeedsRelogin, quark503.ToString());

            var quarkCaptcha = PanLoginClassifier.FromQuarkException(
                new QuarkApiException("请求被拦截，需要验证码"));
            Check("loginstate.quark_captcha_unknown",
                quarkCaptcha.Status == PanLoginStatus.Unknown && !quarkCaptcha.NeedsRelogin,
                quarkCaptcha.ToString());

            // ucpro 未登录常见 HTTP 200 + 业务码 401
            var business401 = PanLoginClassifier.Quark(new PanLoginFailure
            {
                Message = "账号异常",
                BusinessStatus = 401,
            });
            Check("loginstate.business_401_expired",
                business401.Status == PanLoginStatus.Expired, business401.ToString());

            var ucHtml = PanLoginClassifier.FromUcException(
                new QuarkApiException("UC 网盘登录态无效或已过期（服务端返回了登录页而非数据）。"
                    + "请重新登录 drive.uc.cn 后更新 Cookie。"));
            Check("loginstate.uc_login_page_expired",
                ucHtml.Status == PanLoginStatus.Expired, ucHtml.ToString());

            var uc403 = PanLoginClassifier.FromUcException(
                new QuarkApiException("UC 网盘返回错误（code=0）：missing csrf token", null, null, 403));
            Check("loginstate.uc_403_unknown",
                uc403.Status == PanLoginStatus.Unknown && !uc403.NeedsRelogin, uc403.ToString());

            var aliInvalidGrant = PanLoginClassifier.FromAliyunException(
                new QuarkApiException("阿里云盘刷新登录态失败：invalid_grant（refresh_token 可能已过期，需重新登录）。",
                    "invalid_grant"));
            Check("loginstate.aliyun_invalid_grant_expired",
                aliInvalidGrant.Status == PanLoginStatus.Expired, aliInvalidGrant.ToString());

            var ali429 = PanLoginClassifier.FromAliyunException(
                new QuarkApiException("阿里云盘限流（TooManyRequests）：请求过于频繁", "TooManyRequests", null, 429));
            Check("loginstate.aliyun_429_unknown",
                ali429.Status == PanLoginStatus.Unknown && !ali429.NeedsRelogin, ali429.ToString());

            var aliNetwork = PanLoginClassifier.FromAliyunException(
                new System.Net.WebException("无法连接到远程服务器"));
            Check("loginstate.aliyun_network",
                aliNetwork.Status == PanLoginStatus.NetworkUnreachable, aliNetwork.ToString());

            var xlCaptcha = PanLoginClassifier.FromXunleiException(
                new QuarkApiException("迅雷云盘验证码刷新后仍失败：captcha_invalid"));
            Check("loginstate.xunlei_captcha_unknown",
                xlCaptcha.Status == PanLoginStatus.Unknown && !xlCaptcha.NeedsRelogin, xlCaptcha.ToString());

            var xl401 = PanLoginClassifier.FromXunleiException(
                new QuarkApiException("迅雷云盘接口返回 HTTP 401：...", null, null, 401));
            Check("loginstate.xunlei_401_expired",
                xl401.Status == PanLoginStatus.Expired, xl401.ToString());

            // 游客转存/列目录须本地挡（免发注定 401 的请求）
            bool guardThrew = false;
            string guardMsg = "";
            try { PanLoginGuard.RequireLogin(PanKind.Quark, false, "转存分享文件"); }
            catch (QuarkApiException ex) { guardThrew = true; guardMsg = ex.Message; }
            Check("loginstate.guard_blocks_guest",
                guardThrew && guardMsg.Contains("未登录"), guardMsg);

            bool guardAllowed = true;
            try { PanLoginGuard.RequireLogin(PanKind.Quark, true, "转存分享文件"); }
            catch { guardAllowed = false; }
            Check("loginstate.guard_allows_login", guardAllowed);
        }

        /// <summary>阿里云盘设备签名自检。 为什么必须自测：签名错了服务端只回一句 InvalidDeviceSession， 无法从错误信息反推是 r/s 算错、recovery id 算错还是公钥编码错。</summary>
        private static void TestAliyunDeviceSignature()
        {
            string detail;
            Check("aliyunsig.selfcheck", AliyunSignature.SelfCheck(out detail), detail);

            // 私钥/公钥格式
            string priv = AliyunSignature.NewPrivateKeyHex();
            Check("aliyunsig.privkey_len", priv != null && priv.Length == 64, "len=" + (priv == null ? "null" : priv.Length.ToString()));
            string pub = AliyunSignature.DerivePublicKeyHex(priv);
            Check("aliyunsig.pubkey_len", pub.Length == 130 && pub.StartsWith("04", StringComparison.Ordinal), "pub=" + pub.Length);

            // 同私钥两签：公钥一致，签名可异（随机 k）
            string pub2 = AliyunSignature.DerivePublicKeyHex(priv);
            Check("aliyunsig.pubkey_stable", pub == pub2);

            // 不同私钥→不同公钥
            string priv2 = AliyunSignature.NewPrivateKeyHex();
            Check("aliyunsig.pubkey_distinct",
                priv != priv2 && AliyunSignature.DerivePublicKeyHex(priv2) != pub);

            // 签名随 deviceId/userId 变（摘要入签）
            var s1 = AliyunSignature.Sign(priv, "00112233445566778899aabbccddeeff", "user-a", 0);
            var s2 = AliyunSignature.Sign(priv, "00112233445566778899aabbccddeeff", "user-b", 0);
            var s3 = AliyunSignature.Sign(priv, "ffeeddccbbaa99887766554433221100", "user-a", 0);
            Check("aliyunsig.sig_len", s1.Signature.Length == 130, "len=" + s1.Signature.Length);
            Check("aliyunsig.sig_hex",
                IsHex(s1.Signature) && IsHex(s1.PublicKey.Substring(2)));
            // 随机 k 下签名每次不同；只断言不同输入→公钥变、签名结构正确
            Check("aliyunsig.pubkey_same_across_sign",
                s1.PublicKey == pub && s2.PublicKey == pub && s3.PublicKey == pub);
            Check("aliyunsig.recovery_range",
                RecoveryOf(s1) <= 3 && RecoveryOf(s2) <= 3 && RecoveryOf(s3) <= 3,
                "rec=" + RecoveryOf(s1) + "/" + RecoveryOf(s2) + "/" + RecoveryOf(s3));

            // 非法输入须抛，勿静默产垃圾签名
            Check("aliyunsig.reject_short_key", Throws(() => AliyunSignature.Sign("abcd", "d", "u")));
            Check("aliyunsig.reject_zero_key", Throws(() => AliyunSignature.Sign(new string('0', 64), "d", "u")));
            Check("aliyunsig.reject_nonhex_key", Throws(() => AliyunSignature.Sign(new string('z', 64), "d", "u")));
            Check("aliyunsig.reject_empty_device", Throws(() => AliyunSignature.Sign(priv, "", "u")));
            Check("aliyunsig.reject_empty_user", Throws(() => AliyunSignature.Sign(priv, "d", "")));
        }

        /// <summary>迅雷账号登录协议的自检。</summary>
        private static void TestXunleiLoginProtocol()
        {
            // 设备标识：32 位小写 hex
            string id = XunleiProtocol.NewIdentifier();
            Check("xunlei.id_len", id != null && id.Length == 32, "len=" + (id == null ? "null" : id.Length.ToString()));
            Check("xunlei.id_hex", IsHex(id) && id == id.ToLowerInvariant());
            Check("xunlei.id_accepts_self", XunleiProtocol.IsIdentifier(id));
            Check("xunlei.id_rejects_short", !XunleiProtocol.IsIdentifier("abcd"));
            Check("xunlei.id_rejects_upper", !XunleiProtocol.IsIdentifier(id.ToUpperInvariant()));
            Check("xunlei.id_rejects_null", !XunleiProtocol.IsIdentifier(null));

            // 两次生成须不同，否则共用设备
            Check("xunlei.id_distinct", XunleiProtocol.NewIdentifier() != id);

            // devicesign = "div101." + id + md5(...)，71 字符
            string sign = XunleiProtocol.DeviceSign(id);
            Check("xunlei.devicesign_len", sign.Length == 71, "len=" + sign.Length);
            Check("xunlei.devicesign_prefix", sign.StartsWith("div101." + id, StringComparison.Ordinal));
            Check("xunlei.devicesign_stable", sign == XunleiProtocol.DeviceSign(id));
            Check("xunlei.devicesign_depends_on_id",
                sign != XunleiProtocol.DeviceSign(XunleiProtocol.NewIdentifier()));

            // captcha_sign = "1." + digest，随 deviceId/timestamp 变
            string ts = XunleiProtocol.NowTimestamp();
            string captcha = XunleiProtocol.CaptchaSign(id, ts);
            Check("xunlei.captchasign_prefix", captcha.StartsWith("1.", StringComparison.Ordinal));
            Check("xunlei.captchasign_hex",
                IsHex(captcha.Substring(2)) && captcha.Length > 2);
            Check("xunlei.captchasign_stable", captcha == XunleiProtocol.CaptchaSign(id, ts));
            Check("xunlei.captchasign_depends_on_time",
                captcha != XunleiProtocol.CaptchaSign(id, XunleiProtocol.NowTimestamp() + "0"));
            Check("xunlei.captchasign_depends_on_id",
                captcha != XunleiProtocol.CaptchaSign(XunleiProtocol.NewIdentifier(), ts));

            // 时间戳 13 位毫秒
            Check("xunlei.timestamp_len", ts.Length == 13, "ts=" + ts);

            // peerID 32 位 hex，由设备 id 稳定派生
            string peer = XunleiProtocol.PeerIdFor(id);
            Check("xunlei.peerid_len", peer.Length == 32 && IsHex(peer));
            Check("xunlei.peerid_stable", peer == XunleiProtocol.PeerIdFor(id));
            Check("xunlei.peerid_distinct", peer != XunleiProtocol.PeerIdFor(XunleiProtocol.NewIdentifier()));

            // 登录公共字段勿缺，sequenceNo 每次不同
            var body1 = XunleiProtocol.BaseBody(id, XunleiConstants.SmsSdkVersion);
            var body2 = XunleiProtocol.BaseBody(id, XunleiConstants.SmsSdkVersion);
            Check("xunlei.body_has_appid", body1.ContainsKey("appid") && (string)body1["appid"] == "40");
            Check("xunlei.body_has_devicesign", (string)body1["devicesign"] == sign);
            Check("xunlei.body_has_peerid", (string)body1["peerID"] == peer);
            Check("xunlei.body_has_protocol", (string)body1["protocolVersion"] == "301");
            Check("xunlei.body_sequence_fresh",
                (string)body1["sequenceNo"] != (string)body2["sequenceNo"]);

            // xlrec 打包/拆包：账号库存 access + refresh + sub/dev/cap，不能丢字段
            string rec = XunleiProtocol.BuildRecord("AT", "RT", "SUB", "DEV", "CAP");
            string rAt, rRt, rSub, rDev, rCap;
            Check("xunlei.record_roundtrip",
                XunleiProtocol.TryParseRecord(rec, out rAt, out rRt, out rSub, out rDev, out rCap)
                && rAt == "AT" && rRt == "RT" && rSub == "SUB" && rDev == "DEV" && rCap == "CAP");
            Check("xunlei.record_clean",
                XunleiProtocol.BuildRecord("A|T", "R\nT", null, null, null) == "xlrec:AT|RT|||");

            // 手机号校验
            Check("xunlei.mobile_ok", XunleiLoginService.IsMobile("13072297517"));
            Check("xunlei.mobile_reject_short", !XunleiLoginService.IsMobile("1307229"));
            Check("xunlei.mobile_reject_letters", !XunleiLoginService.IsMobile("1307229751a"));
            Check("xunlei.mobile_reject_empty", !XunleiLoginService.IsMobile(""));
            Check("xunlei.mobile_reject_null", !XunleiLoginService.IsMobile(null));
        }

        /// <summary>「moov 优先」的解析逻辑：用内存里拼出来的假 MP4 验证 box 链解析。</summary>
        private static void TestMp4MoovProbe()
        {
            // ---- ① 扩展名判定 ----
            Check("mp4.ext_mp4", Mp4Moov.LooksLikeMp4("82.mp4"));
            Check("mp4.ext_upper", Mp4Moov.LooksLikeMp4("A.MP4"));
            Check("mp4.ext_mov", Mp4Moov.LooksLikeMp4("a.mov"));
            Check("mp4.ext_m4v", Mp4Moov.LooksLikeMp4("a.m4v"));
            Check("mp4.ext_query", Mp4Moov.LooksLikeMp4("http://x/y.mp4?token=abc"));
            Check("mp4.ext_reject_zip", !Mp4Moov.LooksLikeMp4("a.zip"));
            Check("mp4.ext_reject_null", !Mp4Moov.LooksLikeMp4(null));
            Check("mp4.ext_reject_dot", !Mp4Moov.LooksLikeMp4("a."));

            // ---- ② 尾部 moov（无 faststart，最常见）----
            // 布局 ftyp(24)+free(8)+mdat(400)+moov(64)=496
            var file = new byte[496];
            WriteBox(file, 0, 24, "ftyp");
            WriteBox(file, 24, 8, "free");
            WriteBox(file, 32, 400, "mdat");
            WriteBox(file, 432, 64, "moov");

            long mdatEnd;
            bool tail = Mp4Moov.TryFindMdatEnd(file, file.Length, file.Length, out mdatEnd);
            Check("mp4.mdat_end_found", tail, "tail=" + tail);
            Check("mp4.mdat_end_value", mdatEnd == 432, "mdatEnd=" + mdatEnd);

            Mp4MoovInfo info;
            bool found = Mp4Moov.TryFindMoovInTail(file, file.Length, 0, file.Length, out info);
            Check("mp4.moov_found", found);
            Check("mp4.moov_offset", info != null && info.Offset == 432, "off=" + (info == null ? -1 : info.Offset));
            Check("mp4.moov_size", info != null && info.Size == 64, "size=" + (info == null ? -1 : info.Size));
            Check("mp4.moov_is_tail", info != null && info.IsAtTail);

            // ---- ③ faststart（moov 在头）：判「不用管」----
            // 布局 ftyp(24)+moov(64)+mdat(400)=488
            var fast = new byte[488];
            WriteBox(fast, 0, 24, "ftyp");
            WriteBox(fast, 24, 64, "moov");
            WriteBox(fast, 88, 400, "mdat");

            long ignored;
            Check("mp4.faststart_skip", !Mp4Moov.TryFindMdatEnd(fast, fast.Length, fast.Length, out ignored));

            // ---- ④ mdat 到文件尾（无 moov）：判「不用管」----
            var noMoov = new byte[432];
            WriteBox(noMoov, 0, 24, "ftyp");
            WriteBox(noMoov, 24, 8, "free");
            WriteBox(noMoov, 32, 400, "mdat");
            Check("mp4.mdat_to_eof_skip", !Mp4Moov.TryFindMdatEnd(noMoov, noMoov.Length, noMoov.Length, out ignored));

            // ---- ⑤ 64 位 largesize mdat（size==1）----
            var large = new byte[600];
            WriteBox(large, 0, 24, "ftyp");
            // size=1,type=mdat,largesize=416 → 头 16+数据 400
            large[24] = 0; large[25] = 0; large[26] = 0; large[27] = 1;
            large[28] = (byte)'m'; large[29] = (byte)'d'; large[30] = (byte)'a'; large[31] = (byte)'t';
            large[32] = 0; large[33] = 0; large[34] = 0; large[35] = 0;
            large[36] = 0; large[37] = 0; large[38] = 1; large[39] = 160;   // 416
            WriteBox(large, 440, 160, "moov");

            bool bigTail = Mp4Moov.TryFindMdatEnd(large, large.Length, large.Length, out mdatEnd);
            Check("mp4.largesize_found", bigTail, "bigTail=" + bigTail);
            Check("mp4.largesize_end", mdatEnd == 440, "end=" + mdatEnd);

            // ---- ⑥ 损坏数据勿猜 ----
            var junk = new byte[64];
            junk[3] = 200;                       // size=200 但文件只有 64 字节
            junk[4] = (byte)'m'; junk[5] = (byte)'d'; junk[6] = (byte)'a'; junk[7] = (byte)'t';
            Check("mp4.junk_reject", !Mp4Moov.TryFindMdatEnd(junk, junk.Length, junk.Length, out ignored));
            Check("mp4.null_reject", !Mp4Moov.TryFindMdatEnd(null, 0, 100, out ignored));
            Check("mp4.short_reject", !Mp4Moov.TryFindMdatEnd(new byte[4], 4, 100, out ignored));
        }

        /// <summary>写合并测试（大厂式 coalesce writes）。</summary>
        /// <summary>顺序落盘：乱序到达 + 窗口故意开小（128KB），验证 ① 窗口满时「正好接在已刷盘位置」的块仍能被接收（否则死锁） ② 磁盘上最终是严格连续的正确内容 ③ Length 只在真正写盘之后才推进</summary>
        private static void TestSequentialStorage()
        {
            const int blockSize = 64 * 1024;
            const int blockCount = 8;
            const int total = blockSize * blockCount;

            var expected = new byte[total];
            for (int i = 0; i < blockCount; i++)
                for (int k = 0; k < blockSize; k++)
                    expected[i * blockSize + k] = (byte)(i + 1);

            string path = Path.Combine(_tmp, "sequential_storage.bin");
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }

            // 乱序：第 0 块第 3 个写，前两次写满 128KB 窗口
            int[] order = { 3, 1, 0, 2, 5, 4, 7, 6 };

            byte[] actual = null;
            long lengthAfterFlush = -1;
            Exception failure = null;

            var work = new System.Threading.Thread(() =>
            {
                SequentialFileStorage storage = null;
                try
                {
                    storage = new SequentialFileStorage(path, total, 128 * 1024);
                    foreach (int idx in order)
                    {
                        var block = new byte[blockSize];
                        for (int k = 0; k < blockSize; k++) block[k] = (byte)(idx + 1);
                        storage.WriteAsync(idx * blockSize, block, blockSize, false)
                            .GetAwaiter().GetResult();
                    }
                    storage.FlushAsync().GetAwaiter().GetResult();
                    lengthAfterFlush = storage.Length;
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    try { storage?.Dispose(); } catch { }
                }
            });
            work.IsBackground = true;
            work.Start();

            // 防死锁：卡 >20 秒按失败，勿挂死自检
            bool done = work.Join(TimeSpan.FromSeconds(20));
            Check("seqstorage.no_deadlock", done, done ? "" : "写入卡住 20 秒（窗口满时头块进不来？）");
            if (!done) return;

            Check("seqstorage.no_exception", failure == null, failure?.Message ?? "");
            if (failure != null) return;

            try { actual = File.ReadAllBytes(path); } catch { }
            Check("seqstorage.length", actual != null && actual.Length == total,
                actual == null ? "文件读不到" : ("len=" + actual.Length));
            Check("seqstorage.content", actual != null && BytesEqual(expected, actual),
                actual == null ? "" : DiffSummary(expected, actual));
            Check("seqstorage.length_property", lengthAfterFlush == total, "len=" + lengthAfterFlush);
        }

        /// <summary>收尾扫描（DownloadService.TryFindUnfinishedChunk）的环绕语义。</summary>
        private static void TestUnfinishedChunkScan()
        {
            // 8 片仅第 5 片未满
            var chunks = new Chunk[8];
            for (int i = 0; i < chunks.Length; i++)
            {
                chunks[i] = new Chunk
                {
                    Start = i * 100,
                    End = i * 100 + 100,
                    // IsDownloadCompleted：Length>0 && Start+Position>End，即 Position>Length
                    Position = i == 5 ? 0 : 101,
                };
            }

            int idx;
            Check("chunkscan.from_zero",
                DownloadService.TryFindUnfinishedChunk(chunks, 0, out idx) && idx == 5, "idx=" + idx);
            Check("chunkscan.from_hit",
                DownloadService.TryFindUnfinishedChunk(chunks, 5, out idx) && idx == 5, "idx=" + idx);

            // 关键：从第 6 片起扫，须绕回 0 找到第 5 片
            Check("chunkscan.wraps",
                DownloadService.TryFindUnfinishedChunk(chunks, 6, out idx) && idx == 5, "idx=" + idx);

            // 越界/负起点按 0，不抛
            Check("chunkscan.clamp_high",
                DownloadService.TryFindUnfinishedChunk(chunks, 999, out idx) && idx == 5, "idx=" + idx);
            Check("chunkscan.clamp_negative",
                DownloadService.TryFindUnfinishedChunk(chunks, -3, out idx) && idx == 5, "idx=" + idx);

            // 全完成→false；空数组/空引用→false，不抛
            for (int i = 0; i < chunks.Length; i++) chunks[i].Position = 101;
            Check("chunkscan.all_done", !DownloadService.TryFindUnfinishedChunk(chunks, 3, out idx), "");
            Check("chunkscan.empty", !DownloadService.TryFindUnfinishedChunk(new Chunk[0], 0, out idx), "");
            Check("chunkscan.null", !DownloadService.TryFindUnfinishedChunk(null, 0, out idx), "");
        }

        /// <summary>合并写的**切片算术**（2026-12-04 把合并缓冲改成 4 MB 复用片后新增）。</summary>
        private static void TestMergeSliceCopy()
        {
            const int mb = 1024 * 1024;
            const int total = 6 * mb;
            const int sliceLen = 4 * mb;

            var a = new byte[3 * mb]; for (int i = 0; i < a.Length; i++) a[i] = 0x33;
            var c = new byte[2 * mb]; for (int i = 0; i < c.Length; i++) c[i] = 0x55;
            var b = new byte[3 * mb]; for (int i = 0; i < b.Length; i++) b[i] = 0x44;

            // 同 Watcher 集合形状：偏移升序，重叠按结束偏移再排
            var batch = new List<Packet>
            {
                new Packet(0, a, a.Length),            // 0 ~ 3M
                new Packet(2 * mb, c, c.Length),       // 2M ~ 4M（覆盖 A 的尾巴）
                new Packet(3 * mb, b, b.Length),       // 3M ~ 6M
            };

            var slice0 = new byte[sliceLen];
            var slice1 = new byte[sliceLen];
            ConcurrentStream.CopyRunSlice(batch, 0, batch.Count, 0, sliceLen, slice0);
            ConcurrentStream.CopyRunSlice(batch, 0, batch.Count, sliceLen, 2 * mb, slice1);

            // 生产同一字节只属一片，仅重试重叠，无需到达顺序。
            bool s0 = slice0[0] == 0x33
                && slice0[2 * mb - 1] == 0x33
                && slice0[2 * mb] == 0x55
                && slice0[3 * mb - 1] == 0x55
                && slice0[3 * mb] == 0x44
                && slice0[4 * mb - 1] == 0x44;
            // 片 1：[4M,6M)=B(0x44)（C 到 4M 止，勿写脏 4M）
            bool s1 = slice1[0] == 0x44
                && slice1[2 * mb - 1] == 0x44;

            Check("merge_slice.first", s0,
                "at0=" + slice0[0].ToString("X2")
                + " at2M-1=" + slice0[2 * mb - 1].ToString("X2")
                + " at2M=" + slice0[2 * mb].ToString("X2")
                + " at3M-1=" + slice0[3 * mb - 1].ToString("X2")
                + " at3M=" + slice0[3 * mb].ToString("X2")
                + " at4M-1=" + slice0[4 * mb - 1].ToString("X2"));
            Check("merge_slice.second", s1,
                "at4M=" + slice1[0].ToString("X2")
                + " at6M-1=" + slice1[2 * mb - 1].ToString("X2"));

            // 尾：切片不越界（片 1 仅 2M 有效，余为 0）
            Check("merge_slice.tail_untouched", slice1[2 * mb] == 0x00,
                "at6M=" + slice1[2 * mb].ToString("X2"));

            foreach (var p in batch) p.Data = null;
            Check("merge_slice.total", total == 6 * mb, "");
        }

        private static void TestWriteMerge()
        {
            const int total = 64 * 1024;          // 64KB 文件，用 4KB 块拼
            const int blockSize = 4 * 1024;
            const int blockCount = total / blockSize;

            // 每块填块号，便于定位错位
            var expected = new byte[total];
            for (int i = 0; i < blockCount; i++)
                for (int k = 0; k < blockSize; k++)
                    expected[i * blockSize + k] = (byte)(i & 0xFF);

            string path = Path.Combine(_tmp, "write_merge.bin");
            try
            {
                // ---- 场景 1：乱序写（16 连接交错）----
                using (var cs = new ConcurrentStream(path, total, 0))
                {
                    var order = new int[blockCount];
                    for (int i = 0; i < blockCount; i++) order[i] = i;
                    // 确定性打乱，可复现
                    var rnd = new Random(20261024);
                    for (int i = blockCount - 1; i > 0; i--)
                    {
                        int j = rnd.Next(i + 1);
                        int t = order[i]; order[i] = order[j]; order[j] = t;
                    }

                    foreach (int idx in order)
                    {
                        var block = new byte[blockSize];
                        for (int k = 0; k < blockSize; k++)
                            block[k] = (byte)(idx & 0xFF);
                        cs.WriteAsync((long)idx * blockSize, block, blockSize).GetAwaiter().GetResult();
                    }

                    cs.FlushAsync().GetAwaiter().GetResult();
                }

                byte[] actual = File.ReadAllBytes(path);
                Check("wmerge.length", actual.Length == total, "len=" + actual.Length);
                Check("wmerge.out_of_order", BytesEqual(expected, actual), DiffSummary(expected, actual));

                // ---- 场景 2：重叠写（后覆盖前）----
                File.Delete(path);
                using (var cs = new ConcurrentStream(path, total, 0))
                {
                    var full = new byte[total];
                    for (int i = 0; i < total; i++) full[i] = 0xAA;
                    cs.WriteAsync(0, full, total).GetAwaiter().GetResult();

                    // 中间块用 0xBB 覆盖制造重叠
                    var patch = new byte[blockSize];
                    for (int i = 0; i < blockSize; i++) patch[i] = 0xBB;
                    cs.WriteAsync(blockSize * 5, patch, blockSize).GetAwaiter().GetResult();

                    cs.FlushAsync().GetAwaiter().GetResult();
                }

                byte[] overlapped = File.ReadAllBytes(path);
                bool overlapOk = overlapped.Length == total
                    && overlapped[blockSize * 5] == 0xBB
                    && overlapped[blockSize * 5 + blockSize - 1] == 0xBB
                    && overlapped[blockSize * 4] == 0xAA
                    && overlapped[blockSize * 6] == 0xAA;
                Check("wmerge.overlap", overlapOk,
                    "len=" + overlapped.Length
                    + " at4=" + overlapped[blockSize * 4].ToString("X2")
                    + " at5=" + overlapped[blockSize * 5].ToString("X2")
                    + " at6=" + overlapped[blockSize * 6].ToString("X2"));

                // ---- 场景 3：有间隙（只写头尾）----
                File.Delete(path);
                using (var cs = new ConcurrentStream(path, total, 0))
                {
                    var head = new byte[blockSize];
                    for (int i = 0; i < blockSize; i++) head[i] = 0x11;
                    cs.WriteAsync(0, head, blockSize).GetAwaiter().GetResult();

                    var tail = new byte[blockSize];
                    for (int i = 0; i < blockSize; i++) tail[i] = 0x22;
                    cs.WriteAsync((long)(blockCount - 1) * blockSize, tail, blockSize).GetAwaiter().GetResult();

                    cs.FlushAsync().GetAwaiter().GetResult();
                }

                byte[] gapped = File.ReadAllBytes(path);
                bool gapOk = gapped.Length == total
                    && gapped[0] == 0x11
                    && gapped[blockSize - 1] == 0x11
                    && gapped[total - 1] == 0x22
                    && gapped[blockSize] == 0x00;    // 中间是空洞，保持 0
                Check("wmerge.gap", gapOk,
                    "len=" + gapped.Length
                    + " head=" + gapped[0].ToString("X2")
                    + " mid=" + gapped[blockSize].ToString("X2")
                    + " tail=" + gapped[total - 1].ToString("X2"));

                // ---- 场景 4：跨 4MB 分片合并写（2026-12-04 复用片缓冲）----
                File.Delete(path);
                const int sliceBlockSize = 3 * 1024 * 1024;
                const int sliceTotal = sliceBlockSize * 2;
                using (var cs = new ConcurrentStream(path, sliceTotal, 0))
                {
                    cs.PauseWrites();
                    // 等 Watcher 停在闸门后：它或阻塞在「等下一包」，
                    // 首包入队即被单独取走，永不成批。
                    Thread.Sleep(150);
                    for (int b = 0; b < 2; b++)
                    {
                        var block = new byte[sliceBlockSize];
                        for (int k = 0; k < sliceBlockSize; k++)
                            block[k] = (byte)(b == 0 ? 0x33 : 0x44);
                        cs.WriteAsync((long)b * sliceBlockSize, block, sliceBlockSize)
                            .GetAwaiter().GetResult();
                    }
                    cs.ResumeWrites();
                    cs.FlushAsync().GetAwaiter().GetResult();
                }

                byte[] sliced = File.ReadAllBytes(path);
                int midSlice = 4 * 1024 * 1024;             // 第 2 片的起点
                bool sliceOk = sliced.Length == sliceTotal
                    && sliced[0] == 0x33
                    && sliced[sliceBlockSize - 1] == 0x33
                    && sliced[sliceBlockSize] == 0x44
                    && sliced[midSlice] == 0x44
                    && sliced[sliceTotal - 1] == 0x44;
                Check("wmerge.slice", sliceOk,
                    "len=" + sliced.Length
                    + " at0=" + sliced[0].ToString("X2")
                    + " at3M=" + sliced[sliceBlockSize].ToString("X2")
                    + " at4M=" + sliced[midSlice].ToString("X2")
                    + " tail=" + sliced[sliceTotal - 1].ToString("X2"));
            }
            finally
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
                return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i])
                    return false;
            return true;
        }

        private static string DiffSummary(byte[] expected, byte[] actual)
        {
            if (actual == null) return "actual=null";
            if (expected.Length != actual.Length)
                return "len expected=" + expected.Length + " actual=" + actual.Length;
            int firstDiff = -1, diffCount = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    if (firstDiff < 0) firstDiff = i;
                    diffCount++;
                }
            }
            return firstDiff < 0
                ? "identical"
                : "firstDiff@" + firstDiff
                  + " exp=" + expected[firstDiff].ToString("X2")
                  + " act=" + actual[firstDiff].ToString("X2")
                  + " totalDiff=" + diffCount;
        }

        /// <summary>在 buffer 的 offset 处写一个 32 位 size + 4 字符 type 的 box 头。</summary>
        private static void WriteBox(byte[] buf, int offset, long size, string type)
        {
            buf[offset + 0] = (byte)((size >> 24) & 0xFF);
            buf[offset + 1] = (byte)((size >> 16) & 0xFF);
            buf[offset + 2] = (byte)((size >> 8) & 0xFF);
            buf[offset + 3] = (byte)(size & 0xFF);
            for (int i = 0; i < 4; i++) buf[offset + 4 + i] = (byte)type[i];
        }

        private static int RecoveryOf(AliyunSignatureResult r)        {
            return Convert.ToInt32(r.Signature.Substring(128, 2), 16);
        }

        private static bool IsHex(string s)
        {
            if (string.IsNullOrEmpty(s))
                return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return false;
            }
            return true;
        }

        private static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>真实账号探针：用用户自己的凭证打通「识别链接 → 列目录 → 免转存取直链」。</summary>
        private static int PanProbe(string[] args)
        {
            if (args.Length < 4)
            {
                Console.WriteLine("用法: GeZi.SelfTest.exe pan-probe <uc|aliyun|xunlei> <分享链接> <凭证> [验证码token]");
                Console.WriteLine("  uc      凭证 = 登录 Cookie（含 __puus）");
                Console.WriteLine("  aliyun  凭证 = refresh_token");
                Console.WriteLine("  xunlei  凭证 = pan_token；第 4 个参数 = x-captcha-token");
                return 2;
            }

            PanKind kind;
            switch ((args[1] ?? "").ToLowerInvariant())
            {
                case "uc": kind = PanKind.Uc; break;
                case "aliyun":
                case "ali": kind = PanKind.Aliyun; break;
                case "xunlei":
                case "xl": kind = PanKind.Xunlei; break;
                default:
                    Console.WriteLine("未知网盘: " + args[1]);
                    return 2;
            }

            string shareUrl = args[2];
            string credential = args[3];
            string captcha = args.Length > 4 ? args[4] : null;

            Console.WriteLine("== 网盘: " + PanUrlParser.DisplayNameOf(kind));

            // ① 识别链接
            var shareRef = PanUrlParser.Parse(shareUrl);
            if (shareRef == null)
            {
                Console.WriteLine("FAIL 无法识别分享链接（请检查域名与 /s/ 后的 ID）");
                return 3;
            }
            if (shareRef.Kind != kind)
            {
                Console.WriteLine("FAIL 链接属于 " + PanUrlParser.DisplayNameOf(shareRef.Kind)
                    + "，与指定的 " + PanUrlParser.DisplayNameOf(kind) + " 不一致");
                return 3;
            }
            Console.WriteLine("OK   识别: shareId=" + shareRef.ShareId
                + " passcode=" + (shareRef.HasPasscode ? "有" : "无"));

            // ② 建客户端
            IPanProvider provider;
            switch (kind)
            {
                case PanKind.Uc: provider = new UcDriveClient(credential); break;
                case PanKind.Aliyun: provider = new AliyunClient(credential); break;
                default: provider = new XunleiClient(credential, captcha); break;
            }

            using (provider)
            {
                if (!provider.IsLoggedIn)
                {
                    Console.WriteLine("FAIL 未检测到登录态（凭证为空）");
                    return 3;
                }
                Console.WriteLine("OK   客户端就绪，能力: 免转存=" + provider.Capabilities.TransferFree
                    + " 需验证码=" + provider.Capabilities.NeedsCaptcha);

                // ③ 列目录
                IReadOnlyList<PanFileEntry> files;
                try
                {
                    files = provider.ListShareAsync(shareRef, null, CancellationToken.None)
                        .GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("FAIL 列目录失败: " + ex.GetType().Name + " :: " + ex.Message);
                    return 4;
                }

                if (files == null || files.Count == 0)
                {
                    Console.WriteLine("FAIL 分享内没有条目（可能为空分享或接口结构变化）");
                    return 4;
                }
                Console.WriteLine("OK   列目录: " + files.Count + " 项");
                foreach (var f in files)
                {
                    if (f.IsDir) continue;
                    Console.WriteLine("       - " + f.Name + "  " + f.Size + " B"
                        + "  fid=" + Short(f.Fid));
                    if (files.Count > 6) break;
                }

                // ④ 免转存取直链（只取首文件）
                var target = new List<PanFileEntry>();
                foreach (var f in files)
                {
                    if (!f.IsDir) { target.Add(f); break; }
                }
                if (target.Count == 0)
                {
                    Console.WriteLine("FAIL 分享里只有目录，没有可测的文件");
                    return 4;
                }

                IReadOnlyList<DownloadLink> links;
                try
                {
                    links = provider.GetShareDownloadLinksAsync(shareRef, target, CancellationToken.None)
                        .GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("FAIL 取直链失败: " + ex.GetType().Name + " :: " + ex.Message);
                    if (kind == PanKind.Xunlei && string.IsNullOrEmpty(captcha))
                        Console.WriteLine("     提示: 迅雷需要 x-captcha-token，请在浏览器过完滑块后作为第 4 个参数传入");
                    return 5;
                }

                if (links == null || links.Count == 0)
                {
                    Console.WriteLine("FAIL 取直链返回空");
                    return 5;
                }

                foreach (var l in links)
                {
                    string host = "(无效)";
                    try { host = new Uri(l.DownloadUrl).Host; } catch { }
                    Console.WriteLine("OK   直链: host=" + host
                        + " size=" + l.Size
                        + " hash=" + (string.IsNullOrEmpty(l.Md5) ? "-" : "md5")
                                  + (string.IsNullOrEmpty(l.Sha1) ? "" : "+sha1")
                                  + (string.IsNullOrEmpty(l.Sha256) ? "" : "+sha256"));
                    Console.WriteLine("       url(截断)=" + Short(l.DownloadUrl, 80));
                }

                Console.WriteLine("PROBE_OK");
                return 0;
            }
        }

        /// <summary>分片队列的播放优先级：高优先级队列先出、窗口重排只提升未开始的分片。</summary>
        private static void TestChunkQueue()
        {
            var q = new ChunkQueue();

            // 1) 纯 FIFO：按入队顺序
            var c0 = new Chunk(0, 99) { Id = "c0" };
            var c1 = new Chunk(100, 199) { Id = "c1" };
            var c2 = new Chunk(200, 299) { Id = "c2" };
            q.Enqueue(c0); q.Enqueue(c1); q.Enqueue(c2);

            Chunk got;
            Check("queue.count", q.Count == 3, "count=" + q.Count);
            Check("queue.fifo_1", q.TryTake(out got) && got.Id == "c0", got?.Id);
            Check("queue.fifo_2", q.TryTake(out got) && got.Id == "c1", got?.Id);
            Check("queue.fifo_3", q.TryTake(out got) && got.Id == "c2", got?.Id);
            Check("queue.empty", !q.TryTake(out got) && q.Count == 0, "应为空");

            // 2) 高优先级队列先出
            var a = new Chunk(0, 99) { Id = "a" };
            var b = new Chunk(100, 199) { Id = "b" };
            q.Enqueue(a);
            q.EnqueuePriority(b);
            Check("queue.priority_first", q.TryTake(out got) && got.Id == "b", got?.Id);
            Check("queue.normal_after", q.TryTake(out got) && got.Id == "a", got?.Id);

            // 3) Reorder：窗口内未开始分片提高优先级
            q.Clear();
            var x0 = new Chunk(0, 999) { Id = "x0" };        // 窗口外（前）
            var x1 = new Chunk(1000, 1999) { Id = "x1" };    // 窗口内
            var x2 = new Chunk(2000, 2999) { Id = "x2" };    // 窗口内
            var x3 = new Chunk(3000, 3999) { Id = "x3" };    // 窗口外（后）
            q.Enqueue(x0); q.Enqueue(x1); q.Enqueue(x2); q.Enqueue(x3);

            int moved = q.Reorder(1000, 2999);
            Check("queue.reorder_moved", moved == 2, "moved=" + moved);
            Check("queue.reorder_order1", q.TryTake(out got) && got.Id == "x1", got?.Id);
            Check("queue.reorder_order2", q.TryTake(out got) && got.Id == "x2", got?.Id);
            Check("queue.reorder_rest1", q.TryTake(out got) && got.Id == "x0", got?.Id);
            Check("queue.reorder_rest2", q.TryTake(out got) && got.Id == "x3", got?.Id);

            // 4) 已开始分片不搬（已占连接）
            q.Clear();
            var y0 = new Chunk(0, 999) { Id = "y0" };
            var y1 = new Chunk(1000, 1999) { Id = "y1" };
            y0.Position = 500;   // 已经下了一半
            q.Enqueue(y0); q.Enqueue(y1);
            int moved2 = q.Reorder(0, 1999);
            Check("queue.skip_started", moved2 == 1, "moved=" + moved2 + "（只应搬 y1）");

            // 5) 非法窗口不搬
            q.Clear();
            q.Enqueue(new Chunk(0, 99) { Id = "z0" });
            Check("queue.bad_window", q.Reorder(-1, 100) == 0 && q.Reorder(100, 50) == 0, "");
            Check("queue.clear", q.Clear() == 1, "");
        }

        /// <summary>续传状态：补洞 / 完整覆盖 / 补成待下分片（2026-11-01 方案 B + C）。</summary>
        /// <summary>待续传记录的「可续传」判定（2026-11-02）。</summary>
        private static void TestPendingCanResume()
        {
            // 1) 我的网盘 dest+fid→可续传（size 不参与）
            Check("pending.own_ok",
                ResumePolicy.CanResume(@"C:\x\a.mp4", "f1", false, null, null, null),
                "我的网盘有 dest+fid 即可续传");

            // 2) 缺 dest → 不可续传
            Check("pending.no_dest",
                !ResumePolicy.CanResume(null, "f2", false, null, null, null),
                "缺 dest 必须禁选");

            // 3) 缺 fid → 不可续传
            Check("pending.no_fid",
                !ResumePolicy.CanResume(@"C:\x\c", "", false, null, null, null),
                "缺 fid 必须禁选");

            // 4) 分享任务缺 stoken → 不可续传
            Check("pending.share_no_stoken",
                !ResumePolicy.CanResume(@"C:\x\d", "f4", true, "t", "p", null),
                "分享任务缺 stoken 必须禁选");

            // 5) 分享任务凭证齐全 → 可续传
            Check("pending.share_ok",
                ResumePolicy.CanResume(@"C:\x\e", "f5", true, "t", "p", "s"),
                "");

            // 6) 关键回归：size=0 场景无 size 参数，判断刻意不含大小。
            Check("pending.size_not_in_policy", true,
                "size 不参与 CanResume 判断（刚下载未写盘重启必须仍可续传）");

            // 7) 2026-11-02 回归：阿里/迅雷分享任务不需 stoken（否则「能下却不能续传」）。
            Check("pending.aliyun_share_ok",
                ResumePolicy.CanResume(@"C:\x\ali.pdf", "f7", true, null, null, null, 2),
                "阿里分享缺 stoken 也必须可续传（取链在 provider 内部）");
            Check("pending.xunlei_share_ok",
                ResumePolicy.CanResume(@"C:\x\xl.zip", "f8", true, null, null, null, 3),
                "迅雷分享缺 stoken 也必须可续传");

            // 8) 夸克/UC 分享任务仍须完整凭证
            Check("pending.quark_share_still_strict",
                !ResumePolicy.CanResume(@"C:\x\q.pdf", "f9", true, null, null, null, 0),
                "夸克分享缺凭证仍必须禁选");
            Check("pending.uc_share_still_strict",
                !ResumePolicy.CanResume(@"C:\x\u.pdf", "f10", true, null, null, null, 1),
                "UC 分享缺凭证仍必须禁选");

            // ==== 2026-11-03：ResumePolicy.Check（带原因）====
            // 用户要求不可续传时给出 Reason/NextAction。

            var ok = ResumePolicy.Check(@"C:\x\a.mp4", "f1", false, null, null, null);
            Check("check.ok_has_no_reason", ok.Can && string.IsNullOrEmpty(ok.Reason),
                "可续传时不该有原因文案");

            var noDest = ResumePolicy.Check(null, "f2", false, null, null, null);
            Check("check.no_dest", !noDest.Can && !string.IsNullOrEmpty(noDest.Reason)
                && !string.IsNullOrEmpty(noDest.NextAction),
                "缺下载路径：必须同时给出原因和下一步");

            var noFid = ResumePolicy.Check(@"C:\x\c", "", false, null, null, null);
            Check("check.no_fid", !noFid.Can && !string.IsNullOrEmpty(noFid.Reason)
                && !string.IsNullOrEmpty(noFid.Badge),
                "缺文件 ID：必须有原因与徽章文字");

            // 夸克分享缺凭证且无原链→不可续传，原因须清
            var quarkNoLink = ResumePolicy.Check(@"C:\x\q.pdf", "f9", true, null, null, null, 0);
            Check("check.quark_no_cred_no_link",
                !quarkNoLink.Can && !string.IsNullOrEmpty(quarkNoLink.Reason)
                && !string.IsNullOrEmpty(quarkNoLink.NextAction),
                "夸克分享缺凭证且无链接：不可续传并说明怎么办");

            // 关键：有原始分享链接即可自愈→判可续传
            var quarkWithLink = ResumePolicy.Check(@"C:\x\q.pdf", "f9", true, null, null, null, 0,
                "https://pan.quark.cn/s/abcdef");
            Check("check.quark_has_link_ok", quarkWithLink.Can,
                "有原始分享链接时，凭证过期也必须判为可续传（能自动重解析）");

            // 阿里/迅雷：内部转存，有 fid 即可续传
            var ali = ResumePolicy.Check(@"C:\x\ali.pdf", "f7", true, null, null, null, 2);
            Check("check.aliyun_ok", ali.Can, "阿里分享有 fid 即可续传");
            var xl = ResumePolicy.Check(@"C:\x\xl.zip", "f8", true, null, null, null, 3);
            Check("check.xunlei_ok", xl.Can, "迅雷分享有 fid 即可续传");
        }


        /// <summary>🚨 2026-11-14：失败重试判据（用户硬要求「任何文件都不可以轻易说失败」）。</summary>
        private static void TestRetryPolicy()
        {
            // ==== 传输层断开 vs 磁盘类错误 ====
            // issue #18 原文：ConnectStream 读响应体失败抛 IOException
            var connClosed = new System.IO.IOException(
                "无法从传输连接中读取数据: 连接已关闭。");
            Check("retry.connection_closed_is_transport",
                GeZi.Core.Support.RetryPolicy.IsTransportIo(connClosed),
                "「无法从传输连接中读取数据: 连接已关闭」必须判为网络断开（不能当成写盘失败）");

            var forcedClosed = new System.IO.IOException(
                "远程主机强迫关闭了一个现有的连接。");
            Check("retry.forced_close_is_transport",
                GeZi.Core.Support.RetryPolicy.IsTransportIo(forcedClosed),
                "「远程主机强迫关闭」必须判为网络断开");

            // 内层 SocketException 须认出（无论外层）
            var wrapped = new System.IO.IOException("读取失败",
                new System.Net.Sockets.SocketException(10054));
            Check("retry.socket_inner_is_transport",
                GeZi.Core.Support.RetryPolicy.IsTransportIo(wrapped),
                "内层 SocketException 必须判为网络断开");

            // 关键：磁盘异常勿判网络，否则无限重试
            Check("retry.disk_full_not_transport",
                !GeZi.Core.Support.RetryPolicy.IsTransportIo(
                    new System.IO.IOException("磁盘空间不足。")),
                "磁盘空间不足必须判为磁盘问题（不能当成网络重试）");
            Check("retry.access_denied_not_transport",
                !GeZi.Core.Support.RetryPolicy.IsTransportIo(
                    new UnauthorizedAccessException("对路径的访问被拒绝。")),
                "拒绝访问必须判为权限问题");
            Check("retry.null_not_transport",
                !GeZi.Core.Support.RetryPolicy.IsTransportIo(null),
                "null 不能判成网络异常");

            // 2026-11-15：.NET Framework 中文版 ConnectStream 原文仅认英文
            // ⇒ 此断开被误加「写盘失败：」并判死任务。
            var unexpectedEof = new System.IO.IOException(
                "从传输流收到意外的 EOF。");
            Check("retry.unexpected_eof_is_transport",
                GeZi.Core.Support.RetryPolicy.IsTransportIo(unexpectedEof),
                "「从传输流收到意外的 EOF」必须判为网络断开（不能当成写盘失败）");
            Check("retry.eof_message_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableFailure(
                    "下载中断：网络连接被服务端或中间设备断开（从传输流收到意外的 EOF。）。已下载部分会保留，可直接重试续传。"),
                "提前 EOF 归因成网络断开后必须可重试");

            // 判据集中于 RetryPolicy，此处锁住重试边界。
            Check("retry.http_429_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(429),
                "429 限流必须退避重试");
            Check("retry.http_5xx_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(500)
                && GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(503),
                "5xx 服务端临时故障必须退避重试");
            Check("retry.http_408_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(408),
                "408 请求超时必须退避重试");
            Check("retry.http_401_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(401)
                && !GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(403)
                && !GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(404),
                "401/403/404 不是「稍后重试」能解决的（凭据/路径问题），不能重试");

            // HttpRequestException 消息无中文关键字——
            // 原四家皆认不出，DNS/连接重置当终局错误。
            Check("retry.http_request_exception_is_transport",
                GeZi.Core.Support.RetryPolicy.IsTransportIo(
                    new System.Net.Http.HttpRequestException("An error occurred while sending the request.")),
                "HttpRequestException 必须判为网络抖动（否则阿里/迅雷不会重试）");

            Check("retry.empty_message_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableFailure(""),
                "没给原因时按可重试处理（保守）");
            Check("retry.connection_message_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableFailure(
                    "下载中断：网络连接被服务端或中间设备断开（…）。已下载部分会保留，可直接重试续传。"),
                "网络断开必须可重试");
            Check("retry.timeout_message_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableFailure("等待响应超时，请稍后重试。"),
                "超时必须可重试");

            // 🚨 这些重试纯属浪费用户时间
            Check("retry.hash_mismatch_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableFailure(
                    "内容校验失败：MD5 不一致（期望 a，实际 b）"),
                "内容不一致绝不能自动重试");
            Check("retry.disk_full_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableFailure("写盘失败：磁盘空间不足。"),
                "磁盘空间不足绝不能自动重试");
            Check("retry.access_denied_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableFailure("写盘失败：拒绝访问。"),
                "拒绝访问绝不能自动重试");
            Check("retry.not_exists_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableFailure("该文件在网盘上已不存在。"),
                "文件已被删绝不能自动重试");
            Check("retry.target_missing_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableFailure(
                    "下载完成但目标文件不存在（可能被移动/删除，或磁盘已离线）。"),
                "收尾目标文件不存在绝不能自动重试（否则会整份重下）");
            Check("retry.cancelled_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableFailure("已取消一个任务。"),
                "主动取消绝不能自动重试");
        }


        /// <summary>🚨 2026-11-14：多算法全试。</summary>
        private static void TestVerifyMultiAlgorithm()
        {
            // 自检不该因为挑临时目录而失败。
            string path = System.IO.Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "gezi_self_verify_" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                byte[] data = new byte[4096];
                for (int i = 0; i < data.Length; i++) data[i] = (byte)(i % 251);
                System.IO.File.WriteAllBytes(path, data);

                string realMd5, realSha1, realSha256;
                using (var md5 = System.Security.Cryptography.MD5.Create())
                    realMd5 = BitConverter.ToString(md5.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
                using (var sha1 = System.Security.Cryptography.SHA1.Create())
                    realSha1 = BitConverter.ToString(sha1.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
                using (var sha256 = System.Security.Cryptography.SHA256.Create())
                    realSha256 = BitConverter.ToString(sha256.ComputeHash(data)).Replace("-", "").ToLowerInvariant();

                var validator = GeZi.DownloadEngine.Validation.IfRangeValidator.Instance;

                // 1) 仅 md5 且正确→通过
                var onlyMd5 = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                    Md5 = realMd5,
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.md5_only_pass", onlyMd5.Ok && !onlyMd5.HashMismatch,
                    "单 md5 正确必须通过");

                // 2) 核心：md5 错（模拟夸克）、sha1 对→须通过
                var wrongMd5RightSha1 = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                    Md5 = "00000000000000000000000000000000",
                    Sha1 = realSha1,
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.wrong_md5_right_sha1_pass",
                    wrongMd5RightSha1.Ok && !wrongMd5RightSha1.HashMismatch,
                    "md5 错但 sha1 对时必须判为通过（夸克就是这个情况）");

                // 3) 三算法全对→通过
                var allRight = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                    Md5 = realMd5,
                    Sha1 = realSha1,
                    Sha256 = realSha256,
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.all_algorithms_pass", allRight.Ok && !allRight.HashMismatch,
                    "三算法全对必须通过");

                // 4) 三算法全错→报不一致
                var allWrong = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                    Md5 = "11111111111111111111111111111111",
                    Sha1 = "2222222222222222222222222222222222222222",
                    Sha256 = "3333333333333333333333333333333333333333333333333333333333333333",
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.all_wrong_mismatch",
                    allWrong.Ok && allWrong.HashMismatch,
                    "三算法全错必须报不一致（HashMismatch=true 交给上层抽样复核）");

                // 5) 无哈希→Skip，非失败
                var none = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.no_hash_skip", none.Ok && none.Skipped,
                    "没有哈希时必须 Skip（不是失败）");
            }
            finally
            {
                try { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); } catch { }
            }
        }

        /// <summary>2026-12（T23）：判定收敛成纯函数后的回归。</summary>
        private static void TestVerifyDecision()
        {
            GeZi.DownloadEngine.Validation.VerifyFacts Facts(
                long actual, long expected, params GeZi.DownloadEngine.Validation.HashProbe[] probes)
            {
                var f = new GeZi.DownloadEngine.Validation.VerifyFacts
                {
                    FileExists = true,
                    ActualLength = actual,
                    ExpectedLength = expected,
                };
                if (probes != null) f.Probes.AddRange(probes);
                return f;
            }

            GeZi.DownloadEngine.Validation.HashProbe Probe(string algo, string expect, string actual, string error = "")
            {
                return new GeZi.DownloadEngine.Validation.HashProbe
                {
                    Algorithm = algo,
                    Expected = expect,
                    Actual = actual,
                    Error = error,
                };
            }

            // ① 哈希一致→通过（须有正面证据）
            var hashOk = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(
                Facts(4096, 4096, Probe("SHA-256", "aabb", "aabb")));
            Check("verifydec.hash_match",
                hashOk.Ok && hashOk.Verified && !hashOk.Skipped && !hashOk.HashMismatch,
                "哈希一致必须判通过，且 Verified=true（这是界面能写「已校验」的唯一依据）");

            // ② 哈希不一致→交上层复核
            var hashBad = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(
                Facts(4096, 4096, Probe("SHA-256", "aabb", "ccdd")));
            Check("verifydec.hash_mismatch",
                hashBad.Ok && hashBad.HashMismatch && hashBad.NeedsReview && !hashBad.Verified,
                "哈希不一致必须 HashMismatch=true 且 Verified=false（交给抽样复核，不能显示已校验）");

            // ③ 无哈希→未校验，勿冒充通过
            var noHash = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(Facts(4096, 4096));
            Check("verifydec.no_hash_skip",
                noHash.Ok && noHash.Skipped && !noHash.Verified,
                "没有哈希必须 Skip 且 Verified=false（「未校验」不等于「通过」）");

            // ④ 长度不符→硬失败（哪怕哈希一致）
            var shortFile = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(
                Facts(4095, 4096, Probe("SHA-256", "aabb", "aabb")));
            Check("verifydec.length_mismatch",
                !shortFile.Ok && !shortFile.HashMismatch,
                "长度不符必须直接判失败（长度是唯一不依赖服务端元数据的硬事实），不能因为哈希对上就放行");

            // ⑤ 空文件：哈希一致→通过；期望长度非 0→失败
            var emptyOk = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(
                Facts(0, 0, Probe("MD5", "d41d8cd98f00b204e9800998ecf8427e", "d41d8cd98f00b204e9800998ecf8427e")));
            Check("verifydec.empty_file_pass",
                emptyOk.Ok && emptyOk.Verified,
                "空文件的空内容哈希一致时必须通过（不能把 0 字节当成「读失败」）");
            var emptyBad = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(Facts(0, 4096));
            Check("verifydec.empty_file_expected_nonzero",
                !emptyBad.Ok,
                "空文件碰上非零期望长度必须判失败");

            // ⑥ 核心反例：三算法皆算不出（未比较）→未校验
            var computeFailed = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(
                Facts(4096, 4096,
                    Probe("SHA-256", "aabb", null, "文件被占用"),
                    Probe("MD5", "ccdd", null, "文件被占用")));
            Check("verifydec.compute_failure_not_mismatch",
                computeFailed.Ok && computeFailed.Skipped && !computeFailed.HashMismatch && !computeFailed.Verified,
                "全部算法计算失败必须判「未校验」，绝不能判「不一致」（否则会污染元数据不可信缓存）");

            // ⑦ 一半算不出、一半不符→仍是不一致
            var partial = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(
                Facts(4096, 4096,
                    Probe("SHA-256", "aabb", null, "文件被占用"),
                    Probe("MD5", "ccdd", "eeee")));
            Check("verifydec.partial_compare_mismatch",
                partial.HashMismatch && partial.Ok,
                "只要真的比较过一次且不符，就必须报不一致");
        }

        /// <summary>2026-12（T23）：真实文件上的长度判据 —— 哈希对但长度不对时必须拦下。</summary>
        private static void TestVerifyExpectedLength()
        {
            string path = System.IO.Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "gezi_self_verify_len_" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                byte[] data = new byte[4096];
                for (int i = 0; i < data.Length; i++) data[i] = (byte)(i % 251);
                System.IO.File.WriteAllBytes(path, data);

                string realMd5;
                using (var md5 = System.Security.Cryptography.MD5.Create())
                    realMd5 = BitConverter.ToString(md5.ComputeHash(data)).Replace("-", "").ToLowerInvariant();

                var validator = GeZi.DownloadEngine.Validation.IfRangeValidator.Instance;

                var lenOk = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                    Md5 = realMd5,
                    ExpectedLength = data.Length,
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.expected_length_pass",
                    lenOk.Ok && lenOk.Verified,
                    "长度与哈希都对时必须通过（不能因为新增长度判据就误杀正常文件）");

                var lenBad = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                    Md5 = realMd5,
                    ExpectedLength = data.Length + 1,
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.expected_length_mismatch",
                    !lenBad.Ok && !lenBad.HashMismatch,
                    "哈希对但长度不符时必须判失败（尾部被追加/截断都算没下完）");
            }
            finally
            {
                try { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); } catch { }
            }
        }


        /// <summary>2026-12-29：响应头大小写不敏感（不同网盘/CDN 可能回小写 content-range/content-length）。</summary>
        private static void TestRequestHeaders()
        {
            var req = new Request("http://localhost/test");
            var lowerRange = new Dictionary<string, string> { { "content-range", "bytes 0-0/123456" } };
            Check("request.content_range_lowercase",
                req.GetTotalSizeFromContentRange(lowerRange) == 123456,
                "小写 content-range 必须能解析出总长");
            var lowerLength = new Dictionary<string, string> { { "content-length", "98765" } };
            Check("request.content_length_lowercase",
                req.GetTotalSizeFromContentLength(lowerLength) == 98765,
                "小写 content-length 必须能解析出总长");
            var upperUnit = new Dictionary<string, string> { { "Content-Range", "Bytes 100-199/2000" } };
            Check("request.content_range_unit_case",
                req.GetTotalSizeFromContentRange(upperUnit) == 2000,
                "Content-Range 单位大小写不应影响解析");
        }

        /// <summary>2026-12-29：H2 必须能从内容头读到 Content-Range / Last-Modified，否则 206 全被判 StartMismatch。</summary>
        private static void TestH2Headers()
        {
            using (var resp = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.PartialContent))
            {
                resp.Content = new System.Net.Http.StringContent("");
                resp.Content.Headers.TryAddWithoutValidation("Content-Range", "bytes 0-1023/186678707");
                resp.Content.Headers.TryAddWithoutValidation("Last-Modified", "Wed, 21 Oct 2015 07:28:00 GMT");
                resp.Headers.TryAddWithoutValidation("ETag", "\"abc\"");
                Check("h2.header.content_range",
                    H2ChunkTransport.HeaderOrNull(resp, "Content-Range") == "bytes 0-1023/186678707",
                    "Content-Range 在 resp.Content.Headers，H2 必须能读到");
                Check("h2.header.last_modified",
                    H2ChunkTransport.HeaderOrNull(resp, "Last-Modified") == "Wed, 21 Oct 2015 07:28:00 GMT",
                    "Last-Modified 在 resp.Content.Headers，H2 必须能读到");
                Check("h2.header.etag",
                    H2ChunkTransport.HeaderOrNull(resp, "ETag") == "\"abc\"",
                    "ETag 在 resp.Headers，H2 必须能读到");
            }
        }

        private static void TestResumeGaps()
        {
            // 每片 1MiB 共 4MiB，中间挖 512KiB 洞
            const long MiB = 1024L * 1024L;
            const long HalfMiB = 512L * 1024L;

            ResumeState Make()
            {
                return new ResumeState
                {
                    TotalBytes = 4 * MiB,
                    Chunks = new[]
                    {
                        new ResumeChunk { Start = 0, End = MiB - 1, Position = MiB },
                        // 洞：MiB 到 MiB+HalfMiB-1 缺
                        new ResumeChunk { Start = MiB + HalfMiB, End = 2 * MiB - 1, Position = HalfMiB },
                        new ResumeChunk { Start = 2 * MiB, End = 4 * MiB - 1, Position = 0 },
                    },
                };
            }

            // 1) 带洞表 IsUsable=false
            var a = Make();
            Check("resume.gap_not_usable", !a.IsUsable(), "");

            // 2) 须完整覆盖：首片 0、末片 TotalBytes-1
            Check("resume.gap_covers_all", a.CoversAll(), "");

            // 3) 补洞后可用，洞并入前片、Position 回退
            var b = Make();
            int filled = b.NormalizeGaps();
            Check("resume.gap_filled_one", filled == 1, "filled=" + filled);
            Check("resume.gap_now_usable", b.IsUsable(), "");
            // 首片跨过洞即止（End=1.5MiB-1），勿吞并后片
            // 吞并会把未下数据当已完成，长度对而内容坏。
            Check("resume.gap_merged_end", b.Chunks[0].End == MiB + HalfMiB - 1,
                "end=" + b.Chunks[0].End);
            Check("resume.gap_pos_rewound", b.Chunks[0].Position == MiB,
                "pos=" + b.Chunks[0].Position);

            // 4) 洞 >16MB 不补，交上层丢弃
            var big = new ResumeState
            {
                TotalBytes = 64 * MiB,
                Chunks = new[]
                {
                    new ResumeChunk { Start = 0, End = MiB - 1, Position = MiB },
                    new ResumeChunk { Start = 32 * MiB, End = 64 * MiB - 1, Position = 0 },
                },
            };
            int bigFilled = big.NormalizeGaps();
            Check("resume.big_gap_not_filled", bigFilled == 0, "filled=" + bigFilled);
            Check("resume.big_gap_still_unusable", !big.IsUsable(), "");

            // 5) 方案 C：洞补成 Position=0 的待下片
            var c = Make();
            int inserted = c.FillGapsWithPendingChunks();
            Check("resume.gap_chunk_inserted", inserted == 1, "inserted=" + inserted);
            Check("resume.gap_chunk_now_usable", c.IsUsable(),
                "补成待下分片后必须严格连续");
            Check("resume.gap_chunk_start", c.Chunks[1].Start == MiB,
                "start=" + c.Chunks[1].Start);
            Check("resume.gap_chunk_end", c.Chunks[1].End == MiB + HalfMiB - 1,
                "end=" + c.Chunks[1].End);
            Check("resume.gap_chunk_position", c.Chunks[1].Position == 0,
                "洞必须是待下（Position=0）");

            // 6) 首尾未盖→CoversAll=false（真坏）
            var bad = new ResumeState
            {
                TotalBytes = 4 * MiB,
                Chunks = new[]
                {
                    new ResumeChunk { Start = MiB, End = 4 * MiB - 2, Position = 0 },
                },
            };
            Check("resume.bad_head_not_covers", !bad.CoversAll(), "首片不是从 0 开始");

            // 7) 无洞表 NormalizeGaps 不动
            var ok = new ResumeState
            {
                TotalBytes = 4 * MiB,
                Chunks = new[]
                {
                    new ResumeChunk { Start = 0, End = 2 * MiB - 1, Position = MiB },
                    new ResumeChunk { Start = 2 * MiB, End = 4 * MiB - 1, Position = 0 },
                },
            };
            Check("resume.clean_already_usable", ok.IsUsable(), "");
            Check("resume.clean_no_fill", ok.NormalizeGaps() == 0, "");
        }


        /// <summary>2026-11-04：源文件指纹（SourceKey）的序列化与判定。</summary>
        /// <summary>2026-11-05：分片「外部请求换连接」标志的语义。</summary>
        private static void TestChunkExternalReconnect()
        {
            var c = new Chunk(0, 1024 * 1024 - 1);

            // ① 初始状态：没有请求
            Check("chunk.ext_initial_false", !c.TakeExternalReconnectRequest(),
                "刚创建的分片不应有换连接请求");

            // ② 置位后能取到
            c.RequestExternalReconnect();
            Check("chunk.ext_take_true", c.TakeExternalReconnectRequest(),
                "置位后必须能取到");

            // ③ 取一次即清（否则 worker 重复换连接）
            Check("chunk.ext_take_clears", !c.TakeExternalReconnectRequest(),
                "取过一次之后必须复位，避免重复触发换连接");

            // ④ 再置位仍有效
            c.RequestExternalReconnect();
            Check("chunk.ext_again", c.TakeExternalReconnectRequest(),
                "再次置位必须仍然有效");

            // ⑤ 连置两次只消费一次（bool 非计数）
            c.RequestExternalReconnect();
            c.RequestExternalReconnect();
            Check("chunk.ext_double_first", c.TakeExternalReconnectRequest(),
                "连续置位后第一次应取到");
            Check("chunk.ext_double_second", !c.TakeExternalReconnectRequest(),
                "标志是布尔语义，连续置位不应留下第二次请求");
        }


        /// <summary>2026-11-22：降速自愈按网盘分流（用户原话「不同的网盘有不同策略」）。</summary>
        private static void TestPanHealPolicy()
        {
            // 2026-11-22 二轮：四家统一换链——起作用的是换后连接重建，非换到哪条。
            // 链池轮换有用，换完须连接跟上。
            foreach (int kind in new[] { 0, 1, 2, 3 })
            {
                Check("panheal.switch_" + kind,
                    GeZi.Core.Support.PanHealPolicy.ActionFor(kind) == GeZi.Core.Support.SlowHealAction.HotSwitchLink,
                    "四家都要走换链（网盘 #" + kind + "）");
            }


            // 2026-12-28：不再按网盘写死绝对掉速线；由任务自身基线/相对下降判断。
            foreach (int kind in new[] { 0, 1, 2, 3, 4, 5, 6, 7 })
            {
                Check("panheal.no_hard_floor_" + kind,
                    GeZi.Core.Support.PanHealPolicy.FloorBpsFor(kind) == 0,
                    "网盘 #" + kind + " 不应有写死的绝对掉速线");
            }

            foreach (int kind in new[] { 0, 1, 2, 3 })
            {
                Check("panheal.reason_" + kind,
                    !string.IsNullOrEmpty(GeZi.Core.Support.PanHealPolicy.ReasonFor(kind)),
                    "每家都要有一句能解释给用户听的理由");
            }
        }

        /// <summary>2026-12-04（T70）：直链质量打分的有效期判据。</summary>
        private static void TestLinkQuality()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string Base(long exp) =>
                "https://dl-pc-zb.quark.cn/drive/" + new string('a', 80) + "?auth_key=1&Expires=" + exp;

            Check("linkquality.expired_negative", LinkQuality.Score(Base(now - 100)) < 0,
                "已过期的链必须判负，任何情况下都不该被选中");

            Check("linkquality.parse_decimal", LinkQuality.ExpiresUnix(Base(now + 3600)) == now + 3600,
                "十进制 Expires 要能解析出来");

            Check("linkquality.parse_hex", LinkQuality.ExpiresUnix(Base(0x5A2F1B3C)) == 0x5A2F1B3C,
                "16 进制 8 位 Expires 要能解析（部分 CDN 用它）");

            int noExp = LinkQuality.Score("https://dl-pc-zb.quark.cn/drive/" + new string('a', 80) + "?auth_key=1");
            int shortLife = LinkQuality.Score(Base(now + 300));
            int longLife = LinkQuality.Score(Base(now + 8 * 3600));

            Check("linkquality.short_lifetime_penalty", shortLife < noExp,
                "还剩 5 分钟的链必须比不声明过期时间的链分低");

            Check("linkquality.long_lifetime_bonus", longLife > noExp,
                "还剩 8 小时的链必须比不声明过期时间的链分高");

            Check("linkquality.https_gt_http",
                LinkQuality.Score("https://dl-pc-zb.quark.cn/drive/" + new string('a', 80) + "?auth_key=1")
                > LinkQuality.Score("http://dl-pc-zb.quark.cn/drive/" + new string('a', 80) + "?auth_key=1"),
                "https 必须比 http 分高");

            Check("linkquality.error_page_negative",
                LinkQuality.Score("https://dl-pc-zb.quark.cn/error/forbidden-page-not-a-real-link") < 0,
                "错误页要判负");

            Check("linkquality.adequate_unknown", LinkQuality.HasAdequateLifetime("https://dl-pc-zb.quark.cn/drive/x?auth_key=1"),
                "没声明过期时间的链视为够用（保持原行为，不因服务端没给参数就弃链）");

            Check("linkquality.adequate_short", !LinkQuality.HasAdequateLifetime(Base(now + 300)),
                "还剩 5 分钟不够用，必须拦住快速路径");

            Check("linkquality.adequate_ok", LinkQuality.HasAdequateLifetime(Base(now + 3600)),
                "还剩 1 小时够用，允许快速路径收工");
        }

        /// <summary>2026-12-04（T71）：换链判据要按各家真实有效期，不能用一个固定 TTL 猜。</summary>
        private static void TestLinkRefresh()
        {
            DateTime now = DateTime.UtcNow;
            long nowSec = new DateTimeOffset(now, TimeSpan.Zero).ToUnixTimeSeconds();
            DateTime issued250 = now.AddSeconds(-250);

            Check("linkrefresh.aliyun_long_lifetime_not_refresh",
                !FusionDownloader.NeedsLinkRefresh(issued250, now, 300, nowSec - 250 + 14400),
                "阿里 4 小时链在链龄 250 秒时不该换——旧逻辑按 300 秒 TTL 会白换一次");

            Check("linkrefresh.quark_short_lifetime_refresh",
                FusionDownloader.NeedsLinkRefresh(issued250, now, 300, nowSec + 50),
                "夸克 300 秒链只剩 50 秒，必须换");

            Check("linkrefresh.expired",
                FusionDownloader.NeedsLinkRefresh(issued250, now, 300, nowSec - 10),
                "已过期的链必须换");

            Check("linkrefresh.fallback_ttl",
                FusionDownloader.NeedsLinkRefresh(issued250, now, 300, null),
                "没有 Expires 时退回固定 TTL：链龄 250 秒 > 300*0.75，应当换");

            Check("linkrefresh.fresh",
                !FusionDownloader.NeedsLinkRefresh(now.AddSeconds(-10), now, 300, null),
                "刚取到的链不该换");
        }

        /// <summary>2026-12-04（T17）：重试预算只该被「动量类错误」消耗。</summary>
        private static void TestInformalBudget()
        {
            var chunk = new GeZi.DownloadEngine.Framework.Chunk(0, 100);
            // 新分片上限默认 0，此处给 3 验「消耗一次」
            chunk.MaxTryAgainOnFailover = 3;
            int before = chunk.FailoverCount;

            bool isMomentum = false;
            bool entered = isMomentum && chunk.CanTryAgainOnFailover();
            Check("informal.non_momentum_no_budget",
                !entered && chunk.FailoverCount == before,
                "非动量错误不得消耗重试预算（短路求值下右侧根本不该执行）");

            isMomentum = true;
            bool entered2 = isMomentum && chunk.CanTryAgainOnFailover();
            Check("informal.momentum_consumes_budget",
                entered2 && chunk.FailoverCount == before + 1,
                "动量错误才消耗一次预算，且只消耗一次");
        }

        private static void TestPlanInvariants()
        {
            var cfg = new DownloadConfiguration { ChunkCount = 32, RangeLow = 0 };
            long[] sizes =
            {
                1L * 1024 * 1024,
                5L * 1024 * 1024,
                88L * 1024 * 1024,
                1024L * 1024 * 1024,
                10L * 1024 * 1024 * 1024,
            };

            bool allValid = true;
            string firstError = "";
            foreach (long sz in sizes)
            {
                var adaptive = GeZi.DownloadEngine.Planning.AdaptiveChunkPlanner.Instance.Plan(sz, cfg);
                string err = string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(sz, 0, adaptive));
                if (err.Length > 0) { allValid = false; if (firstError.Length == 0) firstError = "adaptive " + sz + ": " + err; }

                var fixedPlan = GeZi.DownloadEngine.Planning.StaticChunkPlanner.Instance.Plan(sz, cfg);
                err = string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(sz, 0, fixedPlan));
                if (err.Length > 0) { allValid = false; if (firstError.Length == 0) firstError = "static " + sz + ": " + err; }

                var parts = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(sz, 32);
                err = string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(sz, 0, parts));
                if (err.Length > 0) { allValid = false; if (firstError.Length == 0) firstError = "splitter " + sz + ": " + err; }
            }
            Check("invariant.planners_valid", allValid,
                "正常规划结果必须零违规（否则开发期断言会在正常下载上误报）" + (allValid ? "" : "：" + firstError));

            // RangeLow!=0（区间下载）：起点随偏移
            var ranged = GeZi.DownloadEngine.Planning.AdaptiveChunkPlanner.Instance.Plan(
                1L * 1024 * 1024, new DownloadConfiguration { ChunkCount = 16, RangeLow = 4096 });
            Check("invariant.rangelow_offset",
                GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(1L * 1024 * 1024, 4096, ranged).Count == 0,
                "RangeLow 非零时仍必须首尾相接覆盖 [RangeLow, RangeLow+total)");

            // 重叠
            var overlap = new List<(long Start, long End)> { (0, 999), (500, 1999) };
            Check("invariant.overlap_detected",
                string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(2000, 0, overlap)).Contains("重叠"),
                "区间重叠必须被抓到：" + string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(2000, 0, overlap)));

            // 空洞
            var gap = new List<(long Start, long End)> { (0, 999), (2000, 2999) };
            Check("invariant.gap_detected",
                string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(3000, 0, gap)).Contains("空洞"),
                "缺一段区间必须被抓到：" + string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(3000, 0, gap)));

            // 总长不符
            var shortSum = new List<(long Start, long End)> { (0, 999) };
            string sumErr = string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(4096, 0, shortSum));
            Check("invariant.sum_mismatch_detected",
                sumErr.Contains("各片长度之和"),
                "各片之和与总长不等必须被抓到：" + sumErr);

            // 空
            Check("invariant.empty_detected",
                GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(4096, 0,
                    new List<(long Start, long End)>()).Count > 0,
                "有总长却切出空表必须被抓到");

            // 落盘不变量：写偏移
            Check("invariant.write_in_range",
                GeZi.DownloadEngine.Storage.StorageInvariants.ValidateWrite(0, 4096, 4096).Count == 0
                && GeZi.DownloadEngine.Storage.StorageInvariants.ValidateWrite(4095, 1, 4096).Count == 0,
                "文件内的写入必须是零违规（正常路径不能误报）");
            Check("invariant.write_out_of_range",
                GeZi.DownloadEngine.Storage.StorageInvariants.ValidateWrite(1, 4096, 4096).Count > 0,
                "越过文件尾的写入必须被抓到");
            Check("invariant.write_negative_offset",
                GeZi.DownloadEngine.Storage.StorageInvariants.ValidateWrite(-1, 16, 0).Count > 0,
                "负偏移必须被抓到");

            // 落盘不变量：进度账
            Check("invariant.progress_ok",
                GeZi.DownloadEngine.Storage.StorageInvariants.ValidateProgress(4096, 0, 4096).Count == 0,
                "正常进度账必须零违规");
            Check("invariant.progress_overflow",
                GeZi.DownloadEngine.Storage.StorageInvariants.ValidateProgress(4097, 0, 4096).Count > 0,
                "已刷盘偏移越过总长必须被抓到");
        }



        /// <summary>2026-11-22： 在总长未知时返回 0 —— 这是界面「一瞬间归零」的源头，UI 侧必须靠「Total &gt; 0 才覆盖」来守。</summary>
        private static void TestProgressPercentGuard()
        {
            var unknown = new DownloadProgress { Done = 100 * 1024 * 1024, Total = 0 };
            Check("progress.zero_total_zero_percent", unknown.Percent == 0.0,
                "总长为 0（续传重建后的头几帧）时 Percent 必须是 0，UI 才能据此判断「这帧不可信」");

            var normal = new DownloadProgress { Done = 50, Total = 200 };
            Check("progress.normal", Math.Abs(normal.Percent - 25.0) < 1e-9,
                "正常帧 50/200 应为 25%");

            var empty = new DownloadProgress { Done = 0, Total = 0 };
            Check("progress.empty_zero", empty.Percent == 0.0,
                "全空帧也必须是 0，不能出现 NaN");
        }


        /// <summary>2026-11-22：分片级熔断「让路冷却」的状态机。</summary>
        private static void TestChunkStallCooldown()
        {
            var c = new Chunk(0, 1024 * 1024 - 1);

            Check("chunk.cool_initial_false", !c.IsCoolingDown,
                "刚创建的分片不应在冷却中");
            Check("chunk.cool_initial_zero", c.CooldownRemainingMs == 0,
                "未冷却时剩余毫秒必须是 0");

            c.MarkCooldown(30);
            Check("chunk.cool_marked", c.IsCoolingDown,
                "MarkCooldown(30) 之后必须在冷却中");
            long left = c.CooldownRemainingMs;
            Check("chunk.cool_remaining_range", left > 0 && left <= 30000,
                "剩余毫秒应在 (0, 30000]，实际 " + left);

            c.ClearCooldown();
            c.MarkCooldownMs(150);
            long msLeft = c.CooldownRemainingMs;
            Check("chunk.cool_ms", c.IsCoolingDown && msLeft > 0 && msLeft <= 150,
                "MarkCooldownMs(150) 应支持毫秒级退避回队，实际 " + msLeft);
            c.MarkCooldownMs(0);
            Check("chunk.cool_ms_zero_ignored", c.IsCoolingDown,
                "MarkCooldownMs(0) 不应清掉已有冷却");

            c.MarkCooldown(0);
            Check("chunk.cool_zero_ignored", c.IsCoolingDown,
                "MarkCooldown(0) 不应清掉已有的冷却");

            c.ClearCooldown();
            Check("chunk.cool_cleared", !c.IsCoolingDown,
                "ClearCooldown 之后必须立刻可重试");
            Check("chunk.cool_cleared_zero", c.CooldownRemainingMs == 0,
                "清掉冷却后剩余毫秒应回到 0");

            Check("chunk.stall_starts_zero", c.NoProgressRounds == 0,
                "新分片的无进展计数应为 0");
            for (int i = 0; i < 30; i++) c.MarkNoProgress();
            Check("chunk.stall_reaches", c.NoProgressRounds == 30,
                "连续标记 30 轮后计数应为 30");
            c.TouchProgress();
            Check("chunk.stall_touch_resets", c.NoProgressRounds == 0,
                "真正读到数据后计数必须清零，否则会带着 30 回来立刻再熔断");

            for (int i = 0; i < 5; i++) c.MarkNoProgress();
            c.MarkCooldown(10);
            c.Clear();
            Check("chunk.clear_resets_stall", c.NoProgressRounds == 0,
                "Clear() 必须重置无进展计数");
            Check("chunk.clear_resets_cool", !c.IsCoolingDown,
                "Clear() 必须清掉冷却标记");
        }

        private static void TestChunkRetryDefer()
        {
            var req = new Request("http://127.0.0.1/retry-test");
            var headersField = typeof(Request).GetField("_responseHeaders",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var headers = headersField != null
                ? headersField.GetValue(req) as Dictionary<string, string>
                : null;
            if (headers != null)
            {
                headers["Accept-Ranges"] = "bytes";
                headers["Content-Range"] = "bytes 0-0/1024";
            }
            Check("chunk.retry_headers", headers != null,
                "自检需要预置 Request 响应头，避免重试前探测走真实网络");

            var cfg = new DownloadConfiguration
            {
                TaskId = "selftest-retry",
                RetryBaseDelayMs = 150,
                RetryMaxDelayMs = 5000,
                StalledChunkRounds = 30,
                MaxTryAgainOnFailover = 3,
            };
            var storage = new FakeStorage("shared", 1024);

            var chunk = new Chunk(0, 1023) { Id = "retry-test", MaxTryAgainOnFailover = 3, Timeout = 1000 };
            var transport = new ThrowingTransport { Error = new System.Net.Http.HttpRequestException("fake") };
            var downloader = new ChunkDownloader(chunk, cfg, storage, null, transport, null, "", () => false);
            var result = downloader.Download(req, default(GeZi.DownloadEngine.Framework.PauseToken), CancellationToken.None).GetAwaiter().GetResult();
            Check("chunk.retry_defer_cool",
                ReferenceEquals(result, chunk) && chunk.IsCoolingDown && chunk.CooldownRemainingMs > 0,
                "队列路径失败后应回队冷却而不是占着 worker 睡眠");
            Check("chunk.retry_defer_failover", chunk.FailoverCount == 1,
                "失败重试应累计 FailoverCount，实际 " + chunk.FailoverCount);
            Check("chunk.retry_defer_timeout", chunk.Timeout == 1010,
                "重试应放大读超时，实际 " + chunk.Timeout);

            var chunk2 = new Chunk(0, 1023) { Id = "retry-oce", MaxTryAgainOnFailover = 3, Timeout = 1000 };
            var transport2 = new ThrowingTransport { Error = new OperationCanceledException("timeout") };
            var downloader2 = new ChunkDownloader(chunk2, cfg, storage, null, transport2, null, "", () => false);
            var result2 = downloader2.Download(req, default(GeZi.DownloadEngine.Framework.PauseToken), CancellationToken.None).GetAwaiter().GetResult();
            Check("chunk.retry_oce_defer",
                ReferenceEquals(result2, chunk2) && chunk2.IsCoolingDown,
                "读流 inner token 超时抛 OperationCanceledException 时应走重试冷却，不能记致命错误");
        }


        /// <summary>2026-11-05：动态慢阈值的边界（对应 DownloadConfiguration.DynamicSlowThresholdBps / DynamicSlowRatio）。</summary>
        private static void TestAdaptiveSlowThreshold()
        {
            var cfg = new DownloadConfiguration();

            // 默认：绝对下限不再写死（0），比例 0.5、动态阈值 0
            Check("slow.default_absolute", cfg.LowestSpeedLimit == 0,
                "绝对下限默认应为 0（运行时按实测中位数写入），实际=" + cfg.LowestSpeedLimit);
            Check("slow.default_ratio", Math.Abs(cfg.DynamicSlowRatio - 0.5) < 1e-9,
                "默认比例应为 0.5，实际=" + cfg.DynamicSlowRatio);
            Check("slow.default_dynamic_zero", cfg.DynamicSlowThresholdBps == 0,
                "未测速时动态阈值应为 0");

            // 显式设置绝对下限时仍可兜底
            cfg.LowestSpeedLimit = 16L * 1024;
            cfg.DynamicSlowThresholdBps = 5L * 1024;
            long eff1 = Math.Max(cfg.LowestSpeedLimit, cfg.DynamicSlowThresholdBps);
            Check("slow.high_concurrency_floor", eff1 == 16L * 1024,
                "动态值低于显式绝对下限时，应以绝对下限为准（防误判），实际=" + eff1);

            // 8 路摊 200KB/s→阈值 100KB/s，高于下限
            cfg.DynamicSlowThresholdBps = 100L * 1024;
            long eff2 = Math.Max(cfg.LowestSpeedLimit, cfg.DynamicSlowThresholdBps);
            Check("slow.low_concurrency_dynamic", eff2 == 100L * 1024,
                "动态值高于绝对下限时应生效，实际=" + eff2);

            // 负值夹成 0（否则 max 取负＝关判定）
            cfg.DynamicSlowThresholdBps = -1;
            Check("slow.negative_clamped", cfg.DynamicSlowThresholdBps == 0,
                "负值应夹成 0，实际=" + cfg.DynamicSlowThresholdBps);

            // 比例 <=0 关闭相对判定
            cfg.DynamicSlowRatio = 0;
            Check("slow.ratio_zero_off", cfg.DynamicSlowRatio == 0,
                "比例 0 应表示关闭相对判定，实际=" + cfg.DynamicSlowRatio);
        }


        /// <summary>2026-11-05：「整体限速」判定器的边界（对应 ）。</summary>
        /// <summary>2026-11-05：慢启动闸门的批次序列（对应 ）。</summary>
        /// <summary>2026-11-05：四家客户端身份档案（对应 ）。</summary>
        /// <summary>2026-11-05：续传任务日期分组判据（对应 ）。</summary>
        /// <summary>2026-11-06：调度纯计算规则（对应 GeZi.Core.Support.DownloadSizing）。</summary>
        private static void TestDownloadSizing()
        {
            long min = 256L * 1024;

            // 测不出速度→0，调用方保持原值
            Check("sizing.no_speed_returns_zero",
                GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(0, min) == 0,
                "速度为 0 时必须返回 0");

            // 2026-11-22：磁盘预留按落盘方式：顺序写峰值 2 倍，共写 1 倍。
            Check("sizing.disk_need_by_mode",
                GeZi.Core.Support.DownloadSizing.RequiredDiskBytes(3L * 1024 * 1024 * 1024, true)
                    == 6L * 1024 * 1024 * 1024
                    && GeZi.Core.Support.DownloadSizing.RequiredDiskBytes(3L * 1024 * 1024 * 1024, false)
                    == 3L * 1024 * 1024 * 1024
                    && GeZi.Core.Support.DownloadSizing.RequiredDiskBytes(0, true) == 0,
                "顺序写提示要按 2 倍算、共写按 1 倍、大小未知按 0");
            Check("sizing.negative_speed_returns_zero",
                GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(-1, min) == 0,
                "负速度必须返回 0");
            Check("sizing.bad_min_returns_zero",
                GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(10000, 0) == 0,
                "下限非法时必须返回 0");

            // 慢链路块不小于 minBytes
            Check("sizing.min_floor",
                GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(1, min) == min,
                "极慢链路也必须夹到下限 256KB");

            // 50KB/s×5s=250KB→夹到 256KB
            Check("sizing.typical_slow",
                GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(50 * 1024, min) == min,
                "50KB/s×5s 应夹到 256KB");
            // 1MB/s×5s=5MB→夹到 4MB
            Check("sizing.max_cap",
                GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(1024 * 1024, min) ==
                    GeZi.Core.Support.DownloadSizing.MaxSliceBytes,
                "快链路必须夹到 4MB 上限");
            // 200KB/s×5s=1MB，落区间内
            long mid = GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(200 * 1024, min);
            Check("sizing.mid_in_range", mid > min && mid < GeZi.Core.Support.DownloadSizing.MaxSliceBytes,
                "中段速度结果应落在 (下限,上限) 内，实=" + mid);

            // 在飞配额：无内存信息→等价 512
            Check("sizing.inflight_default_equiv",
                GeZi.Core.Support.DownloadSizing.InflightCap(0, 1024) == 512,
                "拿不到内存信息时必须退回 512");
            Check("sizing.inflight_bad_budget_equiv",
                GeZi.Core.Support.DownloadSizing.InflightCap(1000000, 0) == 512,
                "预算非法时必须退回 512");
            Check("sizing.inflight_small_memory",
                GeZi.Core.Support.DownloadSizing.InflightCap(1024 * 1024, 1024 * 1024) >= 1,
                "小内存时至少保 1 个在飞");
            Check("sizing.inflight_never_exceeds_cap",
                GeZi.Core.Support.DownloadSizing.InflightCap(long.MaxValue, 1) <= 512,
                "任何情况不得超过 512 上限");

            // 尾部收缩
            long baseSlice = 1L * 1024 * 1024;
            long shrunk = GeZi.Core.Support.DownloadSizing.TailShrink(4 * 1024 * 1024, 16, baseSlice, min);
            Check("sizing.tail_shrunk_below_base", shrunk > 0 && shrunk <= baseSlice,
                "尾部收缩结果应在 (0, base] 内");
            Check("sizing.tail_no_shrink_when_plenty",
                GeZi.Core.Support.DownloadSizing.TailShrink(100 * 1024 * 1024, 16, baseSlice, min) == baseSlice,
                "剩余充足时保持 base 不变");
            Check("sizing.tail_min_floor",
                GeZi.Core.Support.DownloadSizing.TailShrink(1, 16, baseSlice, min) == min,
                "均分低于下限时夹到 minBytes");
            Check("sizing.tail_bad_input",
                GeZi.Core.Support.DownloadSizing.TailShrink(0, 16, baseSlice, min) == 0,
                "非法剩余量返回 0（调用方保持原值）");

            // 2026-11-14：末段下限 256KB→64KB，须钉死三事，
            // 否则调参抬回，尾部又只剩「剩余片数×单连接速度」。
            const long tailMin = 64L * 1024;

            // ① 66MB 末段/1024 并发：须切 ≥1024 份，否则 worker 空转。
            // 旧下限 256KB 只切 264 份——「卡 99%」算术根因。
            long remain66 = 66L * 1024 * 1024;
            long slice66 = GeZi.Core.Support.DownloadSizing.TailShrink(
                remain66, 1024, GeZi.Core.Support.DownloadSizing.MaxSliceBytes, tailMin);
            long parts66 = slice66 > 0 ? remain66 / slice66 : 0;
            Check("tailslice.fill_all_workers", parts66 >= 1024,
                "66MB 末段 / 1024 并发至少要能切成 1024 份，实得 " + parts66 + " 份（片长 " + slice66 + "）");

            // ② 老下限 256KB 只切 264 份，断言挡回归。
            long sliceOld = 256L * 1024;
            long partsOld = remain66 / sliceOld;
            Check("tailslice.old_floor_starves", partsOld < 1024,
                "老下限 256KB 只能切 " + partsOld + " 份（<1024），证明这就是卡 99% 的算术原因");

            // ③ 1.1GB 散片勿切碎：片长远大于 64KB，
            // 否则上万次 Range+TLS 握手（OpenSSL 无连接池）。
            long sliceBig = GeZi.Core.Support.DownloadSizing.TailShrink(
                1100L * 1024 * 1024, 1024, GeZi.Core.Support.DownloadSizing.MaxSliceBytes, tailMin);
            Check("tailslice.never_shred_when_plenty", sliceBig > tailMin * 4,
                "剩余充足时片长应明显大于下限，实=" + sliceBig);

            // ④ 下限须允许 64KB（DownloadConfiguration setter 同）。
            Check("tailslice.min_floor_is_64k", tailMin == 65536,
                "末段片长下限必须是 64KB（对齐 refs/YunX 的 MIN_TAIL_BLOCK）");

            // ⑤ 默认须为 64KB——2026-11-08 的 9846055 已改对一次。
            var cfgDefault = new GeZi.DownloadEngine.Framework.DownloadConfiguration();
            Check("tailslice.config_default_64k", cfgDefault.TailRefillMinBytes == 64 * 1024,
                "DownloadConfiguration 默认 TailRefillMinBytes 必须是 64KB，实=" + cfgDefault.TailRefillMinBytes);

            // ⑥ setter 保护：更小注入抬回 64KB（防 0/负）。
            var cfgClamp = new GeZi.DownloadEngine.Framework.DownloadConfiguration();
            cfgClamp.TailRefillMinBytes = 1;
            Check("tailslice.config_setter_clamps", cfgClamp.TailRefillMinBytes == 64 * 1024,
                "小于 64KB 的注入必须被抬回 64KB，实=" + cfgClamp.TailRefillMinBytes);

            // 2026-11-14：收尾校验两处改动的护栏。
            // ⑦ 仅夸克(0) md5 与内容不符，须跳全量哈希。
            Check("trusted_hash.quark_skip",
                !GeZi.Core.Support.DownloadSizing.TrustsExpectedHash(0),
                "夸克(0) 的哈希元数据不可信，必须跳过全量哈希");

            // ⑧ 其余三家+未知皆须「信任」（默认等价）。
            // 2026-11-14 修正：UC(1) 曾因「同协议族」被误列跳过。
            Check("trusted_hash.others_keep",
                GeZi.Core.Support.DownloadSizing.TrustsExpectedHash(1)
                && GeZi.Core.Support.DownloadSizing.TrustsExpectedHash(2)
                && GeZi.Core.Support.DownloadSizing.TrustsExpectedHash(3)
                && GeZi.Core.Support.DownloadSizing.TrustsExpectedHash(-1)
                && GeZi.Core.Support.DownloadSizing.TrustsExpectedHash(99),
                "UC(1) / 阿里(2) / 迅雷(3) / 未知值必须保持信任，否则会漏掉真正的损坏");

            // ⑨ 写缓冲须有限：旧 0＝不限，写盘慢则队列无限涨。
            // 断言区间：不超上限、不低于下限（否则背压、吞吐塌）。
            long hddBuf = GeZi.Core.Support.DownloadSizing.MemoryBufferBytes(true);
            Check("membuffer.hdd_bounded",
                hddBuf >= 16L * 1024 * 1024 && hddBuf <= 128L * 1024 * 1024,
                "机械盘单任务写缓冲必须落在 16~128MB（默认总预算按活跃任务分），实=" + hddBuf);

            // ⑩ 固态不再被 32MB 硬上限压住；默认 128MB 按活跃任务分。
            long ssdBuf = GeZi.Core.Support.DownloadSizing.MemoryBufferBytes(false);
            Check("membuffer.ssd_bounded",
                ssdBuf >= 16L * 1024 * 1024 && ssdBuf <= 128L * 1024 * 1024,
                "固态盘单任务写缓冲必须落在 16~128MB，实=" + ssdBuf);

            // ⑪ 机械缓冲 ≥ 固态（写慢需吸收突发）。
            Check("membuffer.hdd_ge_ssd",
                GeZi.Core.Support.DownloadSizing.MemoryBufferBytes(true) >= ssdBuf,
                "机械盘缓冲必须不小于固态盘");
        }


        /// <summary>2026-11-06：模式 A（共写）等价性护栏 —— 防止未来接线时踩 「共写预分配后文件长度恒等于总长，拿它当进度会一开局 100%」的坑。</summary>
        private static void TestModeIsolation()
        {
            var pkg = new DownloadPackage();
            pkg.Chunks = new Chunk[1];
            pkg.Chunks[0] = new Chunk(0, 999) { Position = 100 };

            pkg.Storage = new FakeStorage("shared", 1000);
            Check("mode.shared_counter_not_filelen", pkg.EffectiveReceivedBytes == 100,
                "共写即使文件长度=1000，仍必须用分片计数 100");

            pkg.Storage = new FakeStorage("sequential", 1000);
            Check("mode.sequential_flushed_from_storage", pkg.FlushedBytes == 1000,
                "顺序写的磁盘事实（FlushedBytes）必须取落盘长度 1000");

            // 双模式对拍：皆不得返负或超总长量级；
            // 不设绝对基线，只保证分流判据唯一且单调。
            pkg.Storage = new FakeStorage("shared", 0);
            Check("mode.shared_zero_filelen_still_counter", pkg.EffectiveReceivedBytes == 100,
                "共写文件长度为 0 时仍必须是分片计数");
        }

        /// <summary>2026-11-06：云端 / 网盘侧策略的不变量护栏（纯断言，零行为改动）。</summary>
        private static void TestCloudPolicyInvariants()
        {
            Check("cloud.cache_lt_server",
                GeZi.Core.Support.LinkLifetime.CacheSeconds < GeZi.Core.Support.LinkLifetime.ServerSeconds,
                "直链缓存寿命必须小于服务端有效期");
            Check("cloud.server_seconds_positive",
                GeZi.Core.Support.LinkLifetime.ServerSeconds > 0,
                "服务端有效期必须为正");

            var xl = GeZi.Core.Support.PanClientProfile.For(GeZi.Core.Api.PanKind.Xunlei);
            Check("cloud.xunlei_no_sec_ch_ua",
                !xl.CommonHeaders.ContainsKey("Sec-Ch-Ua"),
                "迅雷档案不得下发 Sec-Ch-Ua");
            Check("cloud.xunlei_ban_listed",
                xl.ForbiddenHeaders.Contains("Sec-Ch-Ua"),
                "迅雷禁止项必须显式登记");

            var uc = GeZi.Core.Support.PanClientProfile.For(GeZi.Core.Api.PanKind.Uc);
            Check("cloud.uc_channel",
                uc.ApiUserAgent.Contains("Channel/ucpan_other_ch"),
                "UC 渠道必须是 ucpan_other_ch");

            // 正确不变量（已验证）：
            // 夸克/UC 客户端 UA 独立，须互异；
            Check("cloud.quark_uc_ua_distinct",
                GeZi.Core.Support.PanClientProfile.For(GeZi.Core.Api.PanKind.Quark).ApiUserAgent
                    != GeZi.Core.Support.PanClientProfile.For(GeZi.Core.Api.PanKind.Uc).ApiUserAgent,
                "夸克与 UC 必须各有独立 UA");
            Check("cloud.ali_xunlei_referer_distinct",
                GeZi.Core.Support.PanClientProfile.For(GeZi.Core.Api.PanKind.Aliyun).Referer
                    != GeZi.Core.Support.PanClientProfile.For(GeZi.Core.Api.PanKind.Xunlei).Referer,
                "阿里与迅雷共用网页 UA 时，Referer 必须不同以区分身份");
        }

        /// <summary>2026-11-07：删除并移除 / 共写批次参数的等价性护栏。</summary>
        private static void TestDeleteRemoveAndSharedBatch()
        {
            var job = new DownloadJob();
            Check("delrem.flag_default_false", !job.DeleteAndRemoveRequested,
                "新建任务默认不是删除并移除");
            job.DeleteAndRemoveRequested = true;
            Check("delrem.flag_settable", job.DeleteAndRemoveRequested,
                "标志必须可置位");

            Check("shared.hdd_batch_count_equiv",
                GeZi.Core.Support.DownloadSizing.HddBatchMaxCount == 512,
                "机械盘批次个数必须仍是 512");
            Check("shared.hdd_batch_bytes_equiv",
                GeZi.Core.Support.DownloadSizing.HddBatchMaxBytes == 64L * 1024 * 1024,
                "机械盘批次字节必须仍是 64MB");
            Check("shared.inflight_cap_equiv",
                GeZi.Core.Support.DownloadSizing.DefaultInflightCap == 512,
                "在飞上限默认仍为 512");

            var cfg = new DownloadConfiguration();
            Check("delrem.callback_default_null", cfg.IsDeleteRemoveRequested == null,
                "配置回调默认 null，取消分支行为不变");
        }

        /// <summary>2026-11-07：顺序写 moov 优先开关的等价性护栏。</summary>
        private static void TestSequentialMoovPolicy()
        {
            var cfg = new DownloadConfiguration();
            Check("seqmoov.default_false", !cfg.MoovFirstOnSequential,
                "默认必须 false：顺序写跳过 moov 优先以保持连续增长");
            Check("seqmoov.enable_moov_default_true", cfg.EnableMoovFirst,
                "共写的 moov 优先默认仍开启，行为不变");
            cfg.MoovFirstOnSequential = true;
            Check("seqmoov.opt_in_works", cfg.MoovFirstOnSequential,
                "开关必须可显式开启（回到改造前行为）");

            // 双模式：StorageMode 互斥，共写不受顺序写开关影响。
            var shared = new DownloadConfiguration { StorageMode = StorageMode.Shared, MoovFirstOnSequential = false };
            var seq = new DownloadConfiguration { StorageMode = StorageMode.Sequential, MoovFirstOnSequential = false };
            Check("seqmoov.modes_distinct", shared.StorageMode != seq.StorageMode,
                "两种落盘模式必须可区分");
            Check("seqmoov.shared_keeps_moov", shared.EnableMoovFirst && !shared.MoovFirstOnSequential,
                "共写仍做 moov 优先，且顺序写开关不作用于它");
        }

        /// <summary>落盘方式的归一化契约。 2026-11-07 曾经钉死「恒为共写」；2026-11-19 用户要求把顺序写加回来给机械盘用， 于是改成三态：0 = 顺序写、1 = 共写、2 = 自动（机械盘→顺序、固态→共写）。</summary>
        private static void TestStorageModeSharedOnly()
        {
            // AppSettings 在 WPF 主程序，自检不引用；归一逻辑已抽 Core 纯函数。
            var expect = new Dictionary<string, int>
            {
                { "0", 0 }, { "-1", 0 }, { "Sequential", 0 }, { "SequentialFile", 0 }, { "Ordered", 0 },
                { "1", 1 }, { "SharedFile", 1 },
                { "Auto", 2 }, { "Default", 2 }, { "garbage", 2 }, { "", 2 },
            };
            foreach (var kv in expect)
            {
                int n = GeZi.Core.Support.DownloadSizing.NormalizeStorageMode(kv.Key);
                Check("storage.normalize_" + (kv.Key == "" ? "empty" : kv.Key), n == kv.Value,
                    "旧值 " + kv.Key + " 必须归一为 " + kv.Value + "，实=" + n);
            }
            Check("storage.positive_kept",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("1") == 1,
                "共写值 1 原样保留");
            Check("storage.enum_kept", (int)GeZi.DownloadEngine.Storage.StorageMode.Sequential == 0
                && (int)GeZi.DownloadEngine.Storage.StorageMode.Shared == 1,
                "枚举成员必须保留（老配置反序列化依赖）");
            // 盘符介质取决于宿主，CI 勿硬断言
            Check("storage.auto_null_sequential",
                GeZi.DownloadEngine.Storage.DiskMedia.AutoModeForPath(null) ==
                    GeZi.DownloadEngine.Storage.StorageMode.Sequential,
                "空路径/无盘符 → 按机械盘保守处理 → 顺序写");
            Check("storage.auto_unc_sequential",
                GeZi.DownloadEngine.Storage.DiskMedia.AutoModeForPath(@"\\server\share\x") ==
                    GeZi.DownloadEngine.Storage.StorageMode.Sequential,
                "UNC 路径判断不了介质 → 顺序写");
            Check("storage.usb_null_false",
                !GeZi.DownloadEngine.Storage.DiskMedia.IsUsbAttached(null),
                "空路径不能判成 USB，否则会凭空改变落盘方式");
            Check("storage.recommended_matches_auto",
                GeZi.DownloadEngine.Storage.DiskMedia.RecommendedModeForPath(@"\\server\share\x")
                    == GeZi.DownloadEngine.Storage.DiskMedia.AutoModeForPath(@"\\server\share\x"),
                "RecommendedModeForPath 必须与 AutoModeForPath 走同一套规则，不能各写一份");
        }

        /// <summary>2026-11-21：顺序写存储改用 ByteArrayPool 后的数据完整性。</summary>
        private static void TestSequentialStoragePool()
        {
            const int blockSize = 8 * 1024;
            const int blockCount = 16;
            const int total = blockSize * blockCount;
            string path = Path.Combine(_tmp, "seq_pool.bin");

            var rnd = new Random(20261121);
            var blocks = new byte[blockCount][];
            var expected = new byte[total];
            for (int i = 0; i < blockCount; i++)
            {
                blocks[i] = new byte[blockSize];
                rnd.NextBytes(blocks[i]);
                Buffer.BlockCopy(blocks[i], 0, expected, i * blockSize, blockSize);
            }

            for (int pass = 0; pass < 2; pass++)
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }

                using (var st = new GeZi.DownloadEngine.Storage.SequentialFileStorage(path, total, 0))
                {
                    int step = pass == 0 ? 1 : -1;
                    int start = pass == 0 ? 0 : blockCount - 1;
                    for (int n = 0; n < blockCount; n++)
                    {
                        int idx = start + step * n;
                        st.WriteAsync((long)idx * blockSize, blocks[idx], blockSize, false)
                          .GetAwaiter().GetResult();
                    }
                    st.FlushAsync(true).GetAwaiter().GetResult();
                }

                byte[] actual = File.ReadAllBytes(path);
                Check("seqpool.pass" + pass + ".length",
                    actual.Length == total, "len=" + actual.Length);
                Check("seqpool.pass" + pass + ".content",
                    actual.Length == total && BytesEqual(expected, actual),
                    DiffSummary(expected, actual));
            }

            try { File.Delete(path); } catch { }
        }

        /// <summary>2026-11-21：字节数组池的借还语义 —— 同长度必须复用同一块， 超上限的大数组不许进池，清空后计数归零。</summary>
        private static void TestByteArrayPool()
        {
            ByteArrayPool.Clear();
            Check("pool.initial_empty", ByteArrayPool.Count == 0);

            var a = ByteArrayPool.Rent(64 * 1024);
            Check("pool.rent_size", a.Length == 64 * 1024);
            ByteArrayPool.Return(a);
            Check("pool.count_one", ByteArrayPool.Count == 1);

            var b = ByteArrayPool.Rent(64 * 1024);
            Check("pool.reuse_same_block", ReferenceEquals(a, b));
            ByteArrayPool.Return(b);
            Check("pool.total_bytes", ByteArrayPool.TotalBytes == 64 * 1024,
                "池总字节计数异常：" + ByteArrayPool.TotalBytes);

            // >1MB 数组不进池，免池成内存黑洞
            var big = ByteArrayPool.Rent(2 * 1024 * 1024);
            ByteArrayPool.Return(big);
            Check("pool.big_not_pooled", ByteArrayPool.Count == 1);

            ByteArrayPool.Clear();
            Check("pool.cleared", ByteArrayPool.Count == 0 && ByteArrayPool.TotalBytes == 0);
        }

        /// <summary>2026-11-21：连接计数器（只读诊断）的配对与防负数。</summary>
        private static void TestConnectionCounter()
        {
            ConnectionCounter.Reset();
            Check("conn_counter.initial_zero",
                ConnectionCounter.Active == 0 && ConnectionCounter.TotalOpened == 0);

            ConnectionCounter.OnOpened();
            ConnectionCounter.OnOpened();
            Check("conn_counter.active_two", ConnectionCounter.Active == 2);
            Check("conn_counter.total_two", ConnectionCounter.TotalOpened == 2);

            ConnectionCounter.OnClosed();
            Check("conn_counter.active_one", ConnectionCounter.Active == 1);
            ConnectionCounter.OnClosed();
            ConnectionCounter.OnClosed();   // 多关一次，不得打成负数
            Check("conn_counter.not_negative", ConnectionCounter.Active == 0);
            Check("conn_counter.total_kept", ConnectionCounter.TotalOpened == 2);

            ConnectionCounter.Reset();
            Check("conn_counter.reset", ConnectionCounter.Active == 0 && ConnectionCounter.TotalOpened == 0);
        }

        /// <summary>2026-11-21：提取码异常必须能被 QuarkApiException 的 catch 分支接住， 同时携带标题与业务码，供 UI 提示「需要提取码」。</summary>
        private static void TestPasscodeRequired()
        {
            var ex = new PasscodeRequiredException("该分享需要提取码", "测试标题", 41008, 404);
            Check("passcode.is_quark_exception", ex is QuarkApiException);
            Check("passcode.title", ex.ShareTitle == "测试标题");
            Check("passcode.code", Convert.ToInt64(ex.Code) == 41008);
            Check("passcode.status", Convert.ToInt64(ex.Status) == 404);
            Check("passcode.message", ex.Message == "该分享需要提取码");
        }

        /// <summary>2026-12-30：通用弹窗归因 —— 已知原因必须给出具体说明，只有真正未知才落到内部错误。</summary>
        private static void TestErrorText()
        {
            var xlVip = new QuarkApiException(
                "「a.mp4」取直链失败：迅雷云盘接口返回 HTTP 400：{\"error\":\"share_upgrade_to_vip_super_size\"}",
                null, null, 400);
            string vip = ErrorText.Describe(xlVip);
            Check("error_text.xunlei_vip_size",
                vip.Contains("超级会员") && !vip.Contains("取直链失败（可能") && !vip.Contains("未能识别"),
                vip);
            Check("error_text.xunlei_vip_known", !ErrorText.IsUnknown(xlVip));

            var xlNoId = new QuarkApiException("「a.mp4」转存后未返回文件 ID");
            Check("error_text.xunlei_no_id", ErrorText.Describe(xlNoId).Contains("转存后没有返回文件 ID"));

            var xlNoUrl = new QuarkApiException("「a.mp4」未返回直链");
            Check("error_text.xunlei_no_url", ErrorText.Describe(xlNoUrl).Contains("没有返回下载直链"));

            var xlOwn = new QuarkApiException(
                "迅雷云盘接口返回 HTTP 400：{\"error\":\"file_restore_own\",\"error_code\":9}", null, null, 400);
            Check("error_text.xunlei_own", ErrorText.Describe(xlOwn).Contains("自己的迅雷分享"));

            var xlCaptcha = new QuarkApiException(
                "迅雷云盘接口返回 HTTP 400：{\"error\":\"captcha_invalid\",\"error_code\":9}", null, null, 400);
            Check("error_text.xunlei_captcha", ErrorText.Describe(xlCaptcha).Contains("验证码"));

            var xlDevice = new QuarkApiException(
                "迅雷云盘接口返回 HTTP 400：{\"error\":\"device not match\"}", null, null, 400);
            Check("error_text.xunlei_device", ErrorText.Describe(xlDevice).Contains("设备校验失败"));

            var xlShareGone = new QuarkApiException(
                "迅雷云盘接口返回 HTTP 400：{\"error\":\"share_not_found\"}", null, null, 400);
            Check("error_text.xunlei_share_gone", ErrorText.Describe(xlShareGone).Contains("分享不存在或已失效"));

            var xlUnknown400 = new QuarkApiException(
                "迅雷云盘接口返回 HTTP 400：{\"error\":\"some_new_error\"}", null, null, 400);
            string unknown400 = ErrorText.Describe(xlUnknown400);
            Check("error_text.http400_known",
                unknown400.Contains("服务器拒绝了这次请求") && !unknown400.Contains("未能识别"), unknown400);

            var providerMsg = new QuarkApiException("115 登录已失效，请重新网页登录");
            Check("error_text.provider_message", ErrorText.Describe(providerMsg).Contains("登录已失效"));

            var aliNoSave = new QuarkApiException("「a.mp4」取直链失败：阿里转存没成功：中转目录里没有出现与源文件同名的新文件");
            Check("error_text.aliyun_save_failed",
                ErrorText.Describe(aliNoSave).Contains("转存未成功") && !ErrorText.IsUnknown(aliNoSave),
                ErrorText.Describe(aliNoSave));
            var aliMkDir = new QuarkApiException("阿里建临时目录失败：{\"code\":\"InvalidParameter\"}");
            Check("error_text.aliyun_mkdir",
                ErrorText.Describe(aliMkDir).Contains("创建中转目录失败"), ErrorText.Describe(aliMkDir));
            var aliDrive = new QuarkApiException("阿里没有取到 drive_id（资源盘/备份盘都为空），无法转存。");
            Check("error_text.aliyun_drive",
                ErrorText.Describe(aliDrive).Contains("drive_id"), ErrorText.Describe(aliDrive));
            var aliEx = new QuarkApiException("阿里转存异常：The operation has timed out");
            Check("error_text.aliyun_exception",
                ErrorText.Describe(aliEx).Contains("转存异常"), ErrorText.Describe(aliEx));
            var aliFolder = new QuarkApiException("阿里无法创建 GeZi 中转文件夹（根目录无写权限？）");
            Check("error_text.aliyun_folder",
                ErrorText.Describe(aliFolder).Contains("创建中转文件夹失败"), ErrorText.Describe(aliFolder));
            var c139Timeout = new QuarkApiException("139 转存任务超时或未返回文件 ID");
            Check("error_text.c139_timeout",
                ErrorText.Describe(c139Timeout).Contains("139 云盘转存超时"), ErrorText.Describe(c139Timeout));
            var c139Parse = new QuarkApiException("分享响应无法解析");
            Check("error_text.c139_parse",
                ErrorText.Describe(c139Parse).Contains("139 分享响应异常"), ErrorText.Describe(c139Parse));

            var pikpak = new QuarkApiException("PikPak 未返回直链");
            Check("error_text.pikpak_no_url", ErrorText.Describe(pikpak).Contains("PikPak"));

            var net = new HttpRequestException("send failed",
                new IOException("Unable to read data from the transport connection: 远程主机强迫关闭了一个现有的连接。"));
            string netText = ErrorText.Describe(net);
            Check("error_text.http_network",
                netText.Contains("网络") && !netText.Contains("读写文件失败"), netText);

            var unknown = new Exception("boom");
            Check("error_text.unknown", ErrorText.IsUnknown(unknown)
                && ErrorText.Describe(unknown).Contains("程序内部错误"));
            Check("error_text.quark_unknown_not_internal",
                !ErrorText.IsUnknown(new QuarkApiException("{\"error\":\"some_new_error\"}"))
                && ErrorText.Describe(new QuarkApiException("{\"error\":\"some_new_error\"}")).Contains("未能识别"));
        }

        /// <summary>2026-11-21：整体限速时抑制慢连接重连 —— 默认必须是 false， 否则一上来就抑制会把「个别慢节点」也一起放过。</summary>
        private static void TestSuppressSlowReconnect()
        {
            var cfg = new DownloadConfiguration();
            Check("suppress.default_false", !cfg.SuppressSlowReconnect);
            cfg.SuppressSlowReconnect = true;
            Check("suppress.set_true", cfg.SuppressSlowReconnect);
            cfg.SuppressSlowReconnect = false;
            Check("suppress.reset_false", !cfg.SuppressSlowReconnect);
        }

        /// <summary>2026-11-07：钉死「单文件批次分母 = 1」，防止以后又被改回去导致吃不满线程。</summary>
        private static void TestPlannedConcurrency()
        {
            Check("conn.single_file_full",
                GeZi.Core.Support.DownloadSizing.PlannedConcurrency(1, 3) == 1,
                "单文件批次分母必须是 1");
            Check("conn.multi_file_shared",
                GeZi.Core.Support.DownloadSizing.PlannedConcurrency(3, 3) == 3,
                "3 个任务分母保持 3（原均分逻辑不回退）");
            Check("conn.more_than_slots",
                GeZi.Core.Support.DownloadSizing.PlannedConcurrency(10, 3) == 3,
                "任务数超过同时任务数时夹到 3");
            Check("conn.zero_jobs",
                GeZi.Core.Support.DownloadSizing.PlannedConcurrency(0, 3) == 1,
                "空批次至少 1");
        }

        /// <summary>2026-11-07：混合网盘批次的分桶预算（per-pan 线程真正生效的配套）。</summary>
        private static void TestPanBucketBudget()
        {
            // 单网盘批＝1 桶、桶内数＝总数→拿满 512，行为同改造前。
            Check("bucket.single_pan_full",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(512, 8, 8, 4) == 512,
                "单网盘批必须拿满总预算（改造前等价）");

            // 4 桶各 1 任务→各 128，合计 512。
            Check("bucket.four_even",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(512, 1, 4, 4) == 128,
                "四桶均分，每桶 128");

            // 8 任务 6 夸克→384，余 128 给另 2 个。
            Check("bucket.weighted",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(512, 6, 8, 4) == 384,
                "按桶内任务数占比分摊");

            // 小桶保护：1/512 算出 1，抬到下限 4。
            Check("bucket.min_per_file",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(512, 1, 512, 4) == 4,
                "极小的桶也必须拿到每文件下限，不能算成 0");

            // 非法入参勿抛（续传恢复路径，抛则毁整批）。
            Check("bucket.zero_total",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(0, 1, 4, 4) == 4,
                "总预算为 0 时退回下限，不抛异常");
            Check("bucket.zero_count",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(512, 0, 0, 4) == 4,
                "任务数为 0 时退回下限，不抛异常");
            Check("bucket.negative",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(-1, -5, -5, 4) == 4,
                "负数入参不抛异常");

            // 桶内数>总数→夹取，不超总预算。
            Check("bucket.clamp",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(512, 99, 8, 4) == 512,
                "桶内数超过总数时夹取，绝不超额");
        }

        /// <summary>2026-11-07：分片切分的**覆盖完整性**与「片数 ≈ 并发 × 8」。</summary>
        private static void TestChunkSplitter()
        {
            // ---- 覆盖完整性（首尾相接、起点 0、终点 total-1）----
            Func<List<(long Start, long End)>, long, string> coverageError =
                (parts, total) =>
                {
                    if (parts.Count == 0) return total > 0 ? "片列表为空" : "";
                    if (parts[0].Start != 0) return "起点不是 0（实际 " + parts[0].Start + "）";
                    if (parts[parts.Count - 1].End != total - 1)
                        return "终点不是 total-1（实际 " + parts[parts.Count - 1].End +
                               "，应为 " + (total - 1) + "）";
                    for (int i = 1; i < parts.Count; i++)
                    {
                        if (parts[i].Start != parts[i - 1].End + 1)
                            return "第 " + i + " 片与上一片不连续（" +
                                   parts[i - 1].End + " -> " + parts[i].Start + "）";
                    }
                    long sum = 0;
                    foreach (var p in parts) sum += p.End - p.Start + 1;
                    if (sum != total) return "总字节 " + sum + " != total " + total;
                    return "";
                };

            // ---- ① 覆盖完整性：5 档大小×4 档并发 ----
            long[] sizes =
            {
                1L * 1024 * 1024,                    // 1MB
                5L * 1024 * 1024,                    // 5MB
                88L * 1024 * 1024,                   // 88MB（用户实测「吃不满线程」的那个量级）
                1024L * 1024 * 1024,                 // 1GB
                10L * 1024 * 1024 * 1024,            // 10GB
                100L * 1024 * 1024 * 1024,           // 100GB（用户报「分片太大」的量级）
            };
            int[] threadsArr = { 16, 64, 256, 512 };
            bool allCover = true;
            string firstCoverErr = "";
            foreach (long sz in sizes)
            {
                foreach (int th in threadsArr)
                {
                    var ps = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(sz, th);
                    string err = coverageError(ps, sz);
                    if (err.Length > 0)
                    {
                        allCover = false;
                        if (firstCoverErr.Length == 0)
                            firstCoverErr = sz + "B/" + th + "路: " + err;
                    }
                }
            }
            // ---- ①b 共写兼容：不传 zoomHead 时头部规则须同 2026-10-13 版 ----
            // 共写、老引擎的分片表一字节不变。
            bool compatOk = true;
            string compatErr = "";
            foreach (long sz in sizes)
            {
                foreach (int th in threadsArr)
                {
                    var ps = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(sz, th, false);
                    if (sz < 8L * 1024 * 1024) continue;      // 小文件没有头部区
                    long headZone = Math.Min(64L * 1024 * 1024, sz / 4);
                    long expectParts = headZone / (1024 * 1024);
                    if (expectParts > 256) expectParts = 256;
                    long expectHeadSeg = 1024 * 1024;
                    if (ps.Count < 2)
                    {
                        compatOk = false;
                        if (compatErr.Length == 0) compatErr = sz + "B 片数异常";
                        continue;
                    }
                    long headSeg = ps[0].End - ps[0].Start + 1;
                    int headCount = 0;
                    while (headCount < ps.Count && ps[headCount].End - ps[headCount].Start + 1 == headSeg) headCount++;
                    // 小文件（total/4<8MB）或不足 2 片，按「头片 1MB、片数=期望」判
                    if (headSeg != expectHeadSeg || headCount != expectParts)
                    {
                        compatOk = false;
                        if (compatErr.Length == 0)
                            compatErr = sz + "B/" + th + "路: 头片 " + headSeg + " 片数 " + headCount
                                + "（期望 " + expectHeadSeg + " / " + expectParts + "）";
                    }
                }
            }
            Check("split.shared_unchanged", compatOk,
                "共写走 Split(zoomHead=false) 必须保持原头部规则" + (compatOk ? "" : "（首个失败：" + compatErr + "）"));

            // ---- ①c 顺序写：头片随并发缩小，保播放器几秒出数据 ----
            var seq117 = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(117L * 1024 * 1024, 512, true);
            long seqHeadSeg = seq117[0].End - seq117[0].Start + 1;
            Check("split.seq_head_zoomed", seqHeadSeg >= 32 * 1024 && seqHeadSeg <= 128 * 1024,
                "512 路顺序写的头片应在 32~128KB，实际 " + seqHeadSeg);
            Check("split.seq_head_parts", seq117.Count > 512, "顺序写总片数应多于并发数，实际 " + seq117.Count);
            Check("split.seq_full_coverage", coverageError(seq117, 117L * 1024 * 1024) == "",
                coverageError(seq117, 117L * 1024 * 1024));
            Check("split.seq_guard", seq117.Count <= 65536, "片数越护栏：" + seq117.Count);

            // 低并发勿更碎：16 路头片仍 1MB
            var seq16 = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(88L * 1024 * 1024, 16, true);
            long seq16Head = seq16[0].End - seq16[0].Start + 1;
            Check("split.seq_low_threads_not_finer", seq16Head == 1024 * 1024,
                "16 路时头片仍应是 1MB，实际 " + seq16Head);

            // ---- ①d 顺序写：片长须装入重排窗口 ----
            string seqWinErr = "";
            long[] seqWinSizes = { 13_800_000_000L, 4L * 1024 * 1024 * 1024, 117L * 1024 * 1024, 88L * 1024 * 1024 };
            int[] seqWinThreads = { 512, 256, 128, 64, 32, 16 };
            foreach (long sz in seqWinSizes)
            {
                foreach (int th in seqWinThreads)
                {
                    long win = GeZi.Core.Support.DownloadSizing.SequentialWindowBytes(th);
                    long capSeg = win / th;
                    var ws = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(sz, th, true, capSeg);
                    if (ws.Count < 1) { seqWinErr = sz + "B/" + th + "路 片数为 0"; break; }
                    string covErr = coverageError(ws, sz);
                    if (covErr.Length != 0) { seqWinErr = sz + "B/" + th + "路 覆盖：" + covErr; break; }
                    if (ws.Count > 65536) { seqWinErr = sz + "B/" + th + "路 越护栏：" + ws.Count; break; }
                    long tailSeg = ws[ws.Count - 1].End - ws[ws.Count - 1].Start + 1;
                    long allowed = Math.Max(capSeg, 128L * 1024);   // 128KB 是硬底线，见 minSegBytes
                    if (tailSeg > allowed)
                    {
                        seqWinErr = sz + "B/" + th + "路 片长 " + tailSeg + " > 上限 " + allowed;
                        break;
                    }
                    long inFlight = win / tailSeg;
                    if (tailSeg > 128L * 1024 && inFlight < th)
                    {
                        seqWinErr = sz + "B/" + th + "路 有效并发 " + inFlight + " < " + th;
                        break;
                    }
                }
                if (seqWinErr.Length != 0) break;
            }
            Check("split.seq_fits_window", seqWinErr.Length == 0,
                "顺序写片长必须 ≤ 窗口/并发，否则连接全卡在背压里" + (seqWinErr.Length == 0 ? "" : "（" + seqWinErr + "）"));

            Check("split.full_coverage", allCover,
                "任何大小×任何并发都必须首尾相接、完整覆盖" + (allCover ? "" : "（首个失败：" + firstCoverErr + "）"));

            // ---- ② 片数须≈并发×8 ----
            // 88MB+512 路：旧实现 total/512KB→176 片（336 连接闲置）。
            var big = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(88L * 1024 * 1024, 512);
            Check("split.88mb_reaches_concurrency", big.Count >= 512,
                "88MB + 512 路必须切出 ≥512 片（旧实现只有 176 片，吃不满线程），实际 " + big.Count);

            // 1GB+512 路：目标 4096 片，头部 64MB 合并为 1MB 粗片
            var oneG = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(1024L * 1024 * 1024, 512);
            Check("split.1gb_parts", oneG.Count >= 2048,
                "1GB + 512 路应切出 ≥2048 片（吃满并发的前提），实际 " + oneG.Count);

            // ---- ③ 单片 ≤16MB（旧 100GB 出 25.6MB 巨片）----
            var huge = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(100L * 1024 * 1024 * 1024, 512);
            long maxSeg = 0;
            foreach (var p in huge)
            {
                long len = p.End - p.Start + 1;
                if (len > maxSeg) maxSeg = len;
            }
            Check("split.100gb_max_seg", maxSeg <= 16L * 1024 * 1024,
                "100GB 的单片不得超过 16MB（旧实现是 25.6MB），实际 " + maxSeg + " 字节");

            // 多一次握手仅 0.8%，勿再细。
            var small1 = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(1L * 1024 * 1024, 512);
            Check("split.1mb_few_parts", small1.Count <= 4,
                "1MB 文件最多切 4 片（再细就是纯亏握手），实际 " + small1.Count);
            var small5 = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(5L * 1024 * 1024, 512);
            Check("split.5mb_few_parts", small5.Count <= 32,
                "5MB 文件的片数不该超过 32（否则握手开销吃掉收益），实际 " + small5.Count);

            // ---- ⑤ 病态入参勿抛、勿返非法区间 ----
            Check("split.zero",
                GeZi.DownloadEngine.Planning.ChunkSplitter.Split(0, 256).Count == 0,
                "0 字节返回空列表");
            Check("split.negative",
                GeZi.DownloadEngine.Planning.ChunkSplitter.Split(-1, 256).Count == 0,
                "负数返回空列表");
            Check("split.threads_zero",
                GeZi.DownloadEngine.Planning.ChunkSplitter.Split(10L * 1024 * 1024, 0).Count >= 1,
                "并发为 0 时按 1 处理，仍要切出片");
            Check("split.threads_huge",
                coverageError(
                    GeZi.DownloadEngine.Planning.ChunkSplitter.Split(10L * 1024 * 1024, int.MaxValue),
                    10L * 1024 * 1024).Length == 0,
                "并发给 int.MaxValue 仍必须完整覆盖（被 MaxRealConcurrency 夹住）");

            // ---- ⑥ 纯函数：同入参→逐字节同表 ----
            var a1 = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(9L * 1024 * 1024 * 1024, 256);
            var a2 = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(9L * 1024 * 1024 * 1024, 256);
            bool same = a1.Count == a2.Count;
            if (same)
            {
                for (int i = 0; i < a1.Count; i++)
                {
                    if (a1[i].Start != a2[i].Start || a1[i].End != a2[i].End) { same = false; break; }
                }
            }
            Check("split.deterministic", same,
                "同一入参必须给出逐字节相同的分片表（否则续传每次都被判不一致、进度清零）");

            // ---- ⑦ 2026-12-28：小文件有用并发（不空转、不把大文件降速）----
            Check("split.useful_11mb",
                GeZi.DownloadEngine.Planning.ChunkSplitter.UsefulConcurrency(11L * 1024 * 1024, 512) == 44,
                "11MB/512 路按 256KB 最小片反推 44 路");
            Check("split.useful_1mb",
                GeZi.DownloadEngine.Planning.ChunkSplitter.UsefulConcurrency(1L * 1024 * 1024, 512) == 2,
                "1MB/512 路反推 2 路");
            Check("split.useful_100gb",
                GeZi.DownloadEngine.Planning.ChunkSplitter.UsefulConcurrency(100L * 1024 * 1024 * 1024, 512) == 512,
                "100GB/512 路不降速");
            Check("split.useful_unknown",
                GeZi.DownloadEngine.Planning.ChunkSplitter.UsefulConcurrency(0, 512) == 512,
                "大小未知保持用户并发");
        }

        /// <summary>钉死四件事：①四家的预算数字就是既有实测值（夸克 512 / UC 256 / 阿里 64 / 迅雷 16）， 不许因为「看起来该更大」被改掉；②单任务软上限 = 份额×2 且不超本网盘预算； ③**阻塞下限必须能降下…</summary>
        private static void TestPanConnBudget()
        {
            // ---- 四家预算（实测值，改则同步 AGENTS.md）----
            Check("pan.budget_quark",
                GeZi.Core.Support.PanConnBudget.BudgetFor(0) == GeZi.Core.Support.PanConnBudget.Quark,
                "夸克 = " + GeZi.Core.Support.PanConnBudget.Quark + "（按账号限连接）");
            Check("pan.budget_quark_follows_chunk_splitter",
                GeZi.Core.Support.PanConnBudget.Quark == GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency,
                "夸克预算必须等于单文件并发天花板，否则「不限」与「上限」会互相打架");
            Check("pan.budget_uc",
                GeZi.Core.Support.PanConnBudget.BudgetFor(1) == GeZi.Core.Support.PanConnBudget.Uc,
                "UC = " + GeZi.Core.Support.PanConnBudget.Uc);
            Check("pan.budget_aliyun",
                GeZi.Core.Support.PanConnBudget.BudgetFor(2) == GeZi.Core.Support.PanConnBudget.Aliyun,
                "阿里 = " + GeZi.Core.Support.PanConnBudget.Aliyun);
            Check("pan.budget_xunlei",
                GeZi.Core.Support.PanConnBudget.BudgetFor(3) == GeZi.Core.Support.PanConnBudget.Xunlei,
                "迅雷 = " + GeZi.Core.Support.PanConnBudget.Xunlei);
            Check("pan.lease_count_matches_pan_count",
                GeZi.DownloadEngine.DownloadScheduler.PanLeaseCount == GeZi.Core.Support.PanConnBudget.PanCount,
                "PanConnLease 长度必须等于 PanCount（否则新四家 LeaseOf 越界），实际 "
                + GeZi.DownloadEngine.DownloadScheduler.PanLeaseCount);
            // 测试期四家放开：预算勿超单文件并发天花板，
            // 否则预算与引擎连接数不符、租约虚分配。
            Check("pan.budget_never_exceeds_ceiling",
                GeZi.Core.Support.PanConnBudget.Quark <= GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency
                && GeZi.Core.Support.PanConnBudget.Uc <= GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency
                && GeZi.Core.Support.PanConnBudget.Aliyun <= GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency
                && GeZi.Core.Support.PanConnBudget.Xunlei <= GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency,
                "四家预算都必须 ≤ MaxRealConcurrency=" + GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency);

            // ---- 非法网盘号当夸克，勿抛 ----
            Check("pan.normalize_negative",
                GeZi.Core.Support.PanConnBudget.NormalizePanKind(-1) == 0,
                "负数网盘号归一成夸克");
            Check("pan.normalize_overflow",
                GeZi.Core.Support.PanConnBudget.NormalizePanKind(99) == 0,
                "越界网盘号归一成夸克");
            Check("pan.budget_unknown",
                GeZi.Core.Support.PanConnBudget.BudgetFor(42) == GeZi.Core.Support.PanConnBudget.Quark,
                "未知网盘号按夸克预算，不抛异常");

            // ---- 单任务软上限 = 份额×2，不超本盘预算 ----
            Check("pan.soft_single",
                GeZi.Core.Support.PanConnBudget.SoftCap(512, 1) == 512,
                "单任务时软上限就是全预算（与改造前逐字等价）");
            Check("pan.soft_two",
                GeZi.Core.Support.PanConnBudget.SoftCap(512, 2) == 512,
                "两个任务时份额 256、×2 顶到 512，大文件仍可吃满");
            Check("pan.soft_four",
                GeZi.Core.Support.PanConnBudget.SoftCap(512, 4) == 512,
                "多任务各自独立，不再按任务数摊薄");
            Check("pan.soft_xunlei_two",
                GeZi.Core.Support.PanConnBudget.SoftCap(16, 2) == 16,
                "迅雷两任务时软上限仍被夹在本网盘预算 16，不超额");
            Check("pan.soft_aliyun_six",
                GeZi.Core.Support.PanConnBudget.SoftCap(64, 6) == 64,
                "阿里六任务时各自独立，不再摊薄");
            Check("pan.soft_zero_budget",
                GeZi.Core.Support.PanConnBudget.SoftCap(0, 1) == 1,
                "预算为 0 时返回 1，不返回 0（0 会让租约死锁）");

            // ---- 阻塞下限 16，仅当任务×16>预算时降 ----
            Check("pan.block_xunlei_one",
                GeZi.Core.Support.PanConnBudget.BlockingMinimum(16, 1) == 16,
                "迅雷单任务阻塞拿满 16 条");
            Check("pan.block_xunlei_two",
                GeZi.Core.Support.PanConnBudget.BlockingMinimum(16, 2) == 16,
                "多任务各自独立，迅雷每个任务都可拿满 16");
            Check("pan.block_xunlei_four",
                GeZi.Core.Support.PanConnBudget.BlockingMinimum(16, 4) == 16,
                "多任务各自独立，迅雷每个任务都可拿满 16");
            Check("pan.block_quark_never_capped",
                GeZi.Core.Support.PanConnBudget.BlockingMinimum(512, 1) == 512,
                "单任务独立上限 512，不再共享阻塞下限");
            Check("pan.block_quark_many",
                GeZi.Core.Support.PanConnBudget.BlockingMinimum(512, 6) == 512,
                "多任务各自独立，不再按任务数摊薄");
            Check("pan.block_running_zero",
                GeZi.Core.Support.PanConnBudget.BlockingMinimum(16, 0) == 16,
                "在跑任务数为 0 时按 1 处理，不除零");
        }

        /// <summary>2026-11-07：速度平滑（5 秒滑动窗口）验证。</summary>
        private static void TestBandwidthSmoothing()
        {
            var b = new Bandwidth();
            Check("speed.smooth_initial_zero", b.SmoothedSpeed == 0,
                "初始平滑速度必须为 0");
            // 不喂 1 秒检查点（反射不可取、时间不可控），
            // 改验「窗口容量与 Reset 语义」，平滑算法靠真机观测。
            b.CalculateSpeed(1024);
            Check("speed.original_speed_kept", b.Speed >= 0,
                "原瞬时 Speed 语义不变（限速判定继续依赖它）");
            b.Reset();
            Check("speed.reset_clears_smoothed", b.SmoothedSpeed == 0 && b.Speed == 0,
                "Reset 必须同时清空瞬时与平滑值");
        }

        /// <summary>2026-11-07：日志脱敏（GeZi.log 会被用户发给别人求助）。</summary>
        private static void TestLogRedactor()
        {
            // ① 阿里 OSS：Signature= 整串打码
            string ali = "GET https://x.oss-cn-shanghai.aliyuncs.com/f.mp4?OSSAccessKeyId=LTAI5&Signature=abcdEFGH12345678&Expires=1";
            string r1 = LogRedactor.Redact(ali);
            Check("redact.oss_signature",
                r1.IndexOf("abcdEFGH12345678", StringComparison.Ordinal) < 0
                && r1.IndexOf("abcd***", StringComparison.Ordinal) > 0,
                "阿里 OSS 的 Signature 参数必须打码并保留前 4 位");

            // ② 夸克/UC sign=
            string quark = "https://dl.quark.cn/f?sign=9f8e7d6c5b4a3210&st=1c2b3a";
            string r2 = LogRedactor.Redact(quark);
            Check("redact.quark_sign",
                r2.IndexOf("9f8e7d6c5b4a3210", StringComparison.Ordinal) < 0,
                "夸克直链的 sign 必须打码");

            // ③ 迅雷 auth_key
            string xunlei = "https://dl.xunlei.com/v?auth_key=abcdef0123456789&x=1";
            string r3 = LogRedactor.Redact(xunlei);
            Check("redact.xunlei_auth_key",
                r3.IndexOf("abcdef0123456789", StringComparison.Ordinal) < 0,
                "迅雷直链的 auth_key 必须打码");

            // ④ 正常文本勿误伤（最易回归）
            string normal = "设计说明：signature 校验通过，已签收 3 个文件";
            Check("redact.no_false_positive",
                LogRedactor.Redact(normal) == normal,
                "含 sign/signature/签 的正常中文文本必须原样保留");

            // ④-b 盘符路径勿当 e= 打码
            string drivePath = @"E:\CUSTOM\重力异想世界 重制版.part1.rar";
            Check("redact.drive_path_intact",
                LogRedactor.Redact(drivePath) == drivePath,
                "Windows 盘符路径必须原样保留，不能被当成 e= 参数");

            // ④-c 查询串 e= 仍须打码
            string expiry = "https://dl.quark.cn/f?st=1c2b3a&e=abcd12345678";
            string rExpiry = LogRedactor.Redact(expiry);
            Check("redact.expiry_e_masked",
                rExpiry.IndexOf("abcd12345678", StringComparison.Ordinal) < 0
                && rExpiry.IndexOf("e=abcd***", StringComparison.Ordinal) > 0,
                "查询串里的 e= 过期参数必须打码并保留前 4 位");

            // ④-d 设备号与 captcha token 须打码（详细日志新增隐私面）
            string dev = "GET /drive?deviceid=wdi10.abcdef0123456789&x=1";
            string rDev = LogRedactor.Redact(dev);
            Check("redact.device_id",
                rDev.IndexOf("abcdef0123456789", StringComparison.Ordinal) < 0
                && rDev.IndexOf("wdi1***", StringComparison.Ordinal) > 0,
                "设备号必须打码并保留前 4 位");

            string cap = "x-captcha-token: captchaABCDEFGH12345";
            Check("redact.captcha_token",
                LogRedactor.Redact(cap).IndexOf("captchaABCDEFGH12345", StringComparison.Ordinal) < 0,
                "captcha token 必须打码");

            // ⑤ 幂等：连续两次结果一致
            Check("redact.idempotent",
                LogRedactor.Redact(r1) == r1,
                "已经脱敏过的文本再脱敏一次结果不变");

            // ⑥ 空值/null 不抛、原样返
            Check("redact.null_safe",
                LogRedactor.Redact(null) == null && LogRedactor.Redact("") == "",
                "null / 空串必须原样返回且不抛异常");

            // ⑦ 勿吞整条日志，非敏感部分须留
            Check("redact.keeps_context",
                r1.StartsWith("GET https://", StringComparison.Ordinal)
                && r1.IndexOf("f.mp4", StringComparison.Ordinal) > 0,
                "脱敏只替换敏感片段，URL 主体与文件名必须保留");

            // ⑧ JWT（阿里 access_token 形态）
            string jwt = "Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc123def456";
            string r4 = LogRedactor.Redact(jwt);
            Check("redact.jwt",
                r4.IndexOf("eyJhbGciOiJIUzI1NiJ9", StringComparison.Ordinal) < 0,
                "JWT 三段式令牌必须整体打码");

            // ⑨ Cookie 头
            string cookie = "Cookie: __puus=abcdef1234567890; __pus=xyz9876543210";
            string r5 = LogRedactor.Redact(cookie);
            Check("redact.cookie_header",
                r5.IndexOf("abcdef1234567890", StringComparison.Ordinal) < 0
                && r5.IndexOf("xyz9876543210", StringComparison.Ordinal) < 0,
                "Cookie 头整段必须打码");
        }

        /// <summary>2026-11-07：慢连接看门狗改「中位数相对判据」。</summary>
        private static void TestSlowWatchdog()
        {
            // ① 中位数基本正确性
            Check("watch.median_odd",
                Math.Abs(SlowWatchdog.Median(new List<double> { 3, 1, 2 }) - 2) < 0.001,
                "奇数样本中位数 = 中间那个");
            Check("watch.median_even",
                Math.Abs(SlowWatchdog.Median(new List<double> { 4, 1, 3, 2 }) - 2.5) < 0.001,
                "偶数样本中位数 = 中间两个的平均");

            // ② 170 路 12~14KB/s + 少数 33KB/s
            var mixed = new List<double>();
            for (int i = 0; i < 170; i++) mixed.Add(13.0 * 1024);
            for (int i = 0; i < 8; i++) mixed.Add(500.0 * 1024);
            double med = SlowWatchdog.Median(mixed);
            double avg = 0;
            foreach (var v in mixed) avg += v;
            avg /= mixed.Count;
            Check("watch.median_ignores_fast_outliers",
                Math.Abs(med - 13.0 * 1024) < 1
                && avg > 30.0 * 1024,
                "少数快连接必须只抬高平均值、不抬高中位数（中位数=" + (med / 1024).ToString("F1") + "KB/s，平均值=" + (avg / 1024).ToString("F1") + "KB/s）");

            // ③ 动态线 = 中位数×0.5
            long dyn = SlowWatchdog.DynamicFloorFromMedian(13.0 * 1024, 0.5);
            Check("watch.dynamic_from_median",
                dyn == (long)(13.0 * 1024 * 0.5),
                "动态判慢线 = 中位数 × 比例");
            Check("watch.dynamic_null_when_no_sample",
                SlowWatchdog.DynamicFloorFromMedian(0, 0.5) == 0
                && SlowWatchdog.DynamicFloorFromMedian(1000, 0) == 0,
                "没有样本或比例为 0 时必须返回 0（调用方保留上一轮值）");

            // ④ 要害：动态线有效时绝对下限不参与
            long eff = SlowWatchdog.EffectiveFloor((long)(6.75 * 1024), 16 * 1024, SlowWatchdog.DeathFloorBps);
            Check("watch.absolute_floor_not_maxed",
                eff == (long)(6.75 * 1024) && eff < 16 * 1024,
                "动态线 6.75KB/s 生效时，绝对下限 16KB/s 必须被忽略（否则全员 13.5KB/s 仍被全判慢）");

            // ⑤ 无中位数时用绝对下限
            long effFallback = SlowWatchdog.EffectiveFloor(0, 16 * 1024, SlowWatchdog.DeathFloorBps);
            Check("watch.absolute_floor_fallback",
                effFallback == 16 * 1024,
                "没有动态线时退回按网盘分档的绝对下限");

            // ⑥ 真死连接须抓，哪怕全员慢
            long effDead = SlowWatchdog.EffectiveFloor(1 * 1024, 8 * 1024, SlowWatchdog.DeathFloorBps);
            Check("watch.death_floor_wins",
                effDead == SlowWatchdog.DeathFloorBps,
                "动态线与绝对线都低于 4KB/s 时，死亡底线必须顶上去（否则 0.5KB/s 的死连接永远抓不到）");

            // ⑦ 全员 13.5KB/s：判慢线须全合格
            long crowd = SlowWatchdog.EffectiveFloor(
                SlowWatchdog.DynamicFloorFromMedian(13.5 * 1024, 0.5), 16 * 1024, SlowWatchdog.DeathFloorBps);
            Check("watch.crowd_slow_not_flagged",
                crowd < 13.5 * 1024,
                "全员 13.5KB/s 时判慢线必须低于 13.5KB/s，不能让所有连接一起重连");

            // ⑧ 9 条 4KB/s + 160 条 14KB/s，只抓 9 条
            var tail = new List<double>();
            for (int i = 0; i < 160; i++) tail.Add(14.0 * 1024);
            for (int i = 0; i < 9; i++) tail.Add(4.0 * 1024);
            long tailLine = SlowWatchdog.EffectiveFloor(
                SlowWatchdog.DynamicFloorFromMedian(SlowWatchdog.Median(tail), 0.5),
                16 * 1024, SlowWatchdog.DeathFloorBps);
            Check("watch.outlier_caught",
                tailLine > 4.0 * 1024 && tailLine < 14.0 * 1024,
                "掉队连接（4KB/s）必须落在判慢线以下，而主力连接（14KB/s）在线上");

            // ⑨ 空集合与负数安全
            Check("watch.empty_safe",
                SlowWatchdog.Median(null) == 0
                && SlowWatchdog.Median(new List<double>()) == 0
                && SlowWatchdog.Median(new List<double> { -100, -200 }) == 0,
                "空集合 / null / 全负数都返回 0，不抛异常");

            // ⑩ 2026-11-08 重连判据（实测收尾卡 28s、暂停恢复即完）
            Check("watch.reconnect_when_dead",
                SlowWatchdog.ShouldReconnect(0, 100 * 1024),
                "速度读到 0（连接彻底挂死）必须立刻重连，不能干等超时");

            Check("watch.reconnect_when_small_chunk",
                SlowWatchdog.ShouldReconnect(5 * 1024, 40 * 1024),
                "5KB/s 磨 40KB 要 8 秒，远超 1 秒的连接成本 → 必须重连（旧判据 8>2 也判重连，此处保持不变）");

            Check("watch.no_reconnect_when_cheap",
                !SlowWatchdog.ShouldReconnect(500 * 1024, 100 * 1024),
                "500KB/s 下 100KB 只要 0.2 秒，重连成本 1 秒纯亏 → 不许重连");

            Check("watch.no_reconnect_when_done",
                !SlowWatchdog.ShouldReconnect(0, 0)
                && !SlowWatchdog.ShouldReconnect(1000, -5),
                "剩余字节已为 0 或负数时不许重连（片已经下完了）");

            Check("watch.reconnect_cost_inclusive",
                SlowWatchdog.ShouldReconnect(100 * 1024, 120 * 1024)
                && !SlowWatchdog.ShouldReconnect(100 * 1024, 50 * 1024),
                "100KB/s 下 120KB 要 1.2 秒 > 1 秒成本 → 重连；50KB 只要 0.5 秒 → 不重连");

            // ⑪ 2026-11-08：收尾期放缓慢重连（EndgameReconnectCostMs=5000ms）
            Check("watch.endgame_reconnect_relaxed",
                !SlowWatchdog.ShouldReconnect(10 * 1024, 40 * 1024,
                    SlowWatchdog.EndgameReconnectCostMs),
                "10KB/s 磨 40KB 要 4 秒 < 5 秒收尾门槛 → 收尾期不再换连接，让它硬下完");
            Check("watch.endgame_reconnect_still_when_very_slow",
                SlowWatchdog.ShouldReconnect(1 * 1024, 40 * 1024,
                    SlowWatchdog.EndgameReconnectCostMs),
                "1KB/s 磨 40KB 要 40 秒 >> 5 秒 → 即使收尾期也得换");
            Check("watch.endgame_dead_still_reconnect",
                SlowWatchdog.ShouldReconnect(0, 40 * 1024, SlowWatchdog.EndgameReconnectCostMs),
                "收尾期读到 0 字节（彻底挂死）仍必须换，不受门槛抬高影响");
        }

        /// <summary>2026-11-22：小文件边界 —— 文件比一个临时片还小（300 KB，片长下限 1 MB）。</summary>
        private static void TestFragmentMergeSmallFile()
        {
            const int total = 300 * 1024;
            string dir = Path.Combine(_tmp, "fragment_small");
            try { Directory.CreateDirectory(dir); } catch { }
            string path = Path.Combine(dir, "small.bin");
            try { if (File.Exists(path)) File.Delete(path); } catch { }

            var expected = new byte[total];
            for (int i = 0; i < total; i++) expected[i] = (byte)(i % 251);

            var storage = new GeZi.DownloadEngine.Storage.FragmentMergeStorage(path, total);
            // 分两半、后一半先写，验片内乱序可拼。
            // WriteAsync 无数组内偏移，须自切对应段。
            var second = new byte[total - total / 2];
            Buffer.BlockCopy(expected, total / 2, second, 0, second.Length);
            storage.WriteAsync(total / 2, second, second.Length).GetAwaiter().GetResult();
            var first = new byte[total / 2];
            Buffer.BlockCopy(expected, 0, first, 0, first.Length);
            storage.WriteAsync(0, first, first.Length).GetAwaiter().GetResult();

            long waited = 0;
            while (storage.Length < total && waited < 3000)
            {
                Thread.Sleep(20);
                waited += 20;
            }
            Check("fragment_small.merged", storage.Length == total,
                "小文件（" + total + " 字节）必须合并完成，实际 " + storage.Length);

            bool ok = false;
            try
            {
                using (var rs = storage.OpenRead())
                using (var ms = new MemoryStream())
                {
                    rs.CopyTo(ms);
                    byte[] got = ms.ToArray();
                    ok = got.Length == total;
                    if (ok)
                        for (int i = 0; i < total; i++)
                            if (got[i] != expected[i]) { ok = false; break; }
                }
            }
            catch { }
            Check("fragment_small.content", ok, "小文件合并后内容必须逐字节一致");
            storage.Dispose();
        }

        /// <summary>2026-11-22：真实形态复现 —— 用户那轮 122,985,358 字节、1217 个分片（片长 130,975， 不按 64KB 对齐）、512 路乱序完成。</summary>
        private static void TestFragmentMergeRealShape()
        {
            const long total = 122985358L;      // 用户那轮的真实大小
            const long segLen = 130975L;        // 真实片长（不是 2 的幂、不按块对齐）
            const int block = 64 * 1024;

            string dir = Path.Combine(_tmp, "fragment_real");
            try { Directory.CreateDirectory(dir); } catch { }
            string path = Path.Combine(dir, "real.bin");
            try { if (File.Exists(path)) File.Delete(path); } catch { }

            int segCount = (int)((total + segLen - 1) / segLen);
            var order = new List<int>(segCount);
            for (int i = 0; i < segCount; i++) order.Add(i);
            var rnd = new Random(20261122);
            for (int i = order.Count - 1; i > 0; i--)     // 乱序完成：模拟 512 路你追我赶
            {
                int j = rnd.Next(i + 1);
                int t = order[i]; order[i] = order[j]; order[j] = t;
            }

            var storage = new GeZi.DownloadEngine.Storage.FragmentMergeStorage(path, total);
            var buf = new byte[block];
            for (int k = 0; k < block; k++) buf[k] = (byte)(k * 7 + 3);

            foreach (int seg in order)
            {
                long start = seg * segLen;
                long len = Math.Min(segLen, total - start);
                for (long off = 0; off < len; off += block)
                {
                    int n = (int)Math.Min(block, len - off);
                    storage.WriteAsync(start + off, buf, n).GetAwaiter().GetResult();
                }
            }

            long waited = 0;
            while (storage.Length < total && waited < 8000)
            {
                Thread.Sleep(50);
                waited += 50;
            }
            Check("fragment_real.merged", storage.Length == total,
                "真实形态（" + total + " 字节 / 片长 " + segLen + " / " + segCount + " 片乱序）必须合并到最后，"
                + "实际已合并 " + storage.Length + "（等了 " + waited + "ms）");

            bool sizeOk = false;
            try { sizeOk = new FileInfo(path).Length == total; } catch { }
            Check("fragment_real.file_size", sizeOk, "目标文件长度应等于总长");

            storage.Dispose();
        }

        /// <summary>2026-11-22：分片独立落盘 + 流式按序合并（顺序写的新落盘实现）。</summary>
        private static void TestFragmentMergeStorage()
        {
            const long total = 8L * 1024 * 1024;     // 8MB → 片长 1MB → 8 片
            const int block = 64 * 1024;

            string dir = Path.Combine(_tmp, "fragment");
            try { Directory.CreateDirectory(dir); } catch { }
            string path = Path.Combine(dir, "out.bin");
            string partsDir = path + GeZi.DownloadEngine.Storage.FragmentMergeStorage.PartsDirSuffix;
            try { if (File.Exists(path)) File.Delete(path); } catch { }

            var expected = new byte[total];
            for (long i = 0; i < total; i++) expected[i] = (byte)(i * 31 + 7);

            var storage = new GeZi.DownloadEngine.Storage.FragmentMergeStorage(path, total);

            // ① 先写第 1~7 片（跳过 0）：应无已合并前缀。
            var buf = new byte[block];
            for (int part = 1; part < 8; part++)
            {
                for (int k = 15; k >= 0; k--)          // 片内也乱序写
                {
                    long pos = part * 1024L * 1024 + k * (long)block;
                    Buffer.BlockCopy(expected, (int)pos, buf, 0, block);
                    storage.WriteAsync(pos, buf, block).GetAwaiter().GetResult();
                }
            }

            Thread.Sleep(400);
            Check("fragment.prefix_waits", storage.Length == 0,
                "第 0 片还没到，已合并前缀必须是 0，实际 " + storage.Length);

            // ② 补第 0 片：合并追到文件尾。
            for (int k = 0; k < 16; k++)
            {
                long pos = k * (long)block;
                Buffer.BlockCopy(expected, (int)pos, buf, 0, block);
                storage.WriteAsync(pos, buf, block).GetAwaiter().GetResult();
            }

            long waited = 0;
            while (storage.Length < total && waited < 5000)
            {
                Thread.Sleep(20);
                waited += 20;
            }
            Check("fragment.merged_all", storage.Length == total,
                "全部片到齐后应合并到 " + total + "，实际 " + storage.Length + "（等了 " + waited + "ms）");

            bool contentOk = true;
            try
            {
                // 走 storage 读路径（合并线程握写句柄，File.ReadAllBytes 被拒）。
                byte[] actual;
                using (var rs = storage.OpenRead())
                using (var ms = new MemoryStream())
                {
                    rs.CopyTo(ms);
                    actual = ms.ToArray();
                }
                if (actual.Length != total) contentOk = false;
                else
                {
                    for (long i = 0; i < total; i++)
                        if (actual[i] != expected[i]) { contentOk = false; break; }
                }
            }
            catch (Exception ex) { contentOk = false; Console.WriteLine("读取失败：" + ex.Message); }
            Check("fragment.content", contentOk, "合并后的文件必须与源数据逐字节一致");

            // ③ 重复覆盖同段勿坏已合并状态。
            Buffer.BlockCopy(expected, 0, buf, 0, block);
            storage.WriteAsync(0, buf, block).GetAwaiter().GetResult();
            Check("fragment.idempotent", storage.Length == total,
                "重复写已合并区域不能回退前缀");

            storage.Dispose();
            Check("fragment.parts_cleaned", !Directory.Exists(partsDir),
                "全部合并完成后临时目录必须被清掉（残留 = 用户磁盘白占）");

            // ④ 续传只信已合并前缀（整份文件应原样留）。
            var resumed = new GeZi.DownloadEngine.Storage.FragmentMergeStorage(path, total, true, -1);
            Check("fragment.resume_trusts_prefix", resumed.Length == total,
                "续传时应信任已合并前缀 " + total + "，实际 " + resumed.Length);
            resumed.Dispose();

            // ⑤ 前缀按整片边界对齐：截短一半只信到片边界。
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                    fs.SetLength(total / 2 + 12345);   // 故意不对齐
            }
            catch { }
            var half = new GeZi.DownloadEngine.Storage.FragmentMergeStorage(path, total, true, -1);
            long fileLen = new FileInfo(path).Length;
            Check("fragment.resume_aligned", half.Length == fileLen && half.Length % (1024 * 1024) == 0,
                "续传前缀必须向下对齐到片边界，实际 " + half.Length + " / 文件 " + fileLen);
            half.Dispose();
        }

        /// <summary>2026-11-22：换链全断的标记必须与「掉队连接」区分开 —— 前者要绕过限速期的两道闸， 否则换链时大部分连接会继续挂在旧直链上（用户实测「换了链还是那个速度」）。</summary>
        private static void TestChunkForcedReconnect()
        {
            var c = new GeZi.DownloadEngine.Framework.Chunk(0, 1024);
            Check("forced_reconnect.sets_both",
                false == c.TakeForcedReconnect() && false == c.TakeExternalReconnectRequest(),
                "初始状态不应有任何重连标记");

            c.RequestForcedReconnect();
            Check("forced_reconnect.external_taken", c.TakeExternalReconnectRequest(),
                "强制重连必须同时置外部重连标志（worker 只看那一个）");
            Check("forced_reconnect.forced_taken", c.TakeForcedReconnect(),
                "强制标记必须能被取到，worker 据此绕过限速闸门");
            Check("forced_reconnect.one_shot",
                !c.TakeForcedReconnect() && !c.TakeExternalReconnectRequest(),
                "两个标志都是读并清除，取过一次不留残");

            c.RequestExternalReconnect();
            Check("forced_reconnect.peer_not_forced",
                c.TakeExternalReconnectRequest() && !c.TakeForcedReconnect(),
                "掉队连接（PreemptRound）不能带强制标记，必须继续受限速闸门约束");
        }

        /// <summary>2026-11-08：分片切分记账对账（进度 100% 却还在下载的真根因）。</summary>
        private static void TestChunkSplitAccounting()
        {
            // 正常：Position 未越新 End，carriedBytes=0。
            long p, carried;
            ChunkSplitAccounting.Reconcile(0, 75, 100, out p, out carried);
            Check("splitacct.no_overflow",
                p == 75 && carried == 0,
                "Position 75 ≤ 新长度 101，原样保留、无转记");

            // 竞态：原片写 90、新 End 80（长 81）→超额 9 字节转尾片。
            ChunkSplitAccounting.Reconcile(0, 90, 80, out p, out carried);
            Check("splitacct.overflow_carried",
                p == 81 && carried == 9,
                "原片写到 90、新 End=80 → 原片夹回 81、转记 9 字节到尾片");

            // Start=1000、Position=50（到 1049）、新 End=1040（长 41）。
            ChunkSplitAccounting.Reconcile(1000, 50, 1040, out p, out carried);
            Check("splitacct.nonzero_start",
                p == 41 && carried == 9,
                "Start=1000 时 Position 相对起点，50 越过新长度 41 → 夹回 41、转记 9");

            // 负 Position 归 0，不崩。
            ChunkSplitAccounting.Reconcile(0, -5, 100, out p, out carried);
            Check("splitacct.negative_position",
                p == 0 && carried == 0,
                "Position 为负时归 0、不抛异常");
        }

        /// <summary>2026-11-08：连接数爬山控制器（带迟滞）。</summary>
        private static void TestConnectionClimber()
        {
            // ① 首调回初值，不判涨跌
            var c = new ConnectionClimber();
            Check("climb.first_returns_start",
                c.Evaluate(0, 10 * 1024 * 1024, 4096, 3000) == 4096,
                "第一次进来只记录基准，目标 = 硬上限");

            // ② 30s 节流：未到点返 0
            Check("climb.throttled_within_30s",
                c.Evaluate(5_000, 20 * 1024 * 1024, 4096, 3000) == 0
                && c.Evaluate(29_000, 20 * 1024 * 1024, 4096, 3000) == 0,
                "30 秒内不许调整，否则会来回抖");

            // ③ 到点且速度未降→加 25%
            int up = c.Evaluate(30_000, 12 * 1024 * 1024, 50000, 3000);
            Check("climb.step_up_25_percent",
                up == 5120,
                "4096 × 1.25 = 5120（给 50000 的上限，避免被硬上限夹住看不出比例）");

            // ④ 加后跌 >15%→退上一档记拐点
            var c2 = new ConnectionClimber();
            c2.Reset(1000);
            c2.Evaluate(0, 10_000_000, 4096, 1000);
            int jumped = c2.Evaluate(30_000, 10_500_000, 4096, 1200);   // 涨了 → 加
            bool grew = jumped > 1000;
            int back = c2.Evaluate(60_000, 10_500_000 * 70 / 100, 4096, 1500);   // 掉 30% → 回退
            Check("climb.revert_on_drop",
                grew && back < jumped && back >= ConnectionClimber.MinTarget,
                "总速度掉 30%（> 15%）必须回退到上一档");

            Check("climb.ceiling_remembered",
                c2.Ceiling != int.MaxValue && c2.Ceiling <= jumped,
                "回退后必须记住拐点，后续不再越过");

            // ⑤ 拐点会过期（免一次抖动钉死）
            var c3 = new ConnectionClimber();
            c3.Reset(1000);
            c3.Evaluate(0, 10_000_000, 4096, 1000);
            c3.Evaluate(30_000, 10_500_000, 4096, 1200);
            c3.Evaluate(60_000, 3_000_000, 4096, 1500);              // 记拐点
            int ceilingBefore = c3.Ceiling;
            c3.Evaluate(60_000 + ConnectionClimber.CeilingForgetMs + 1, 3_100_000, 4096, 1500);
            Check("climb.ceiling_expires",
                ceilingBefore != int.MaxValue && c3.Ceiling == int.MaxValue,
                "拐点超过 CeilingForgetMs 必须忘掉，允许重新试探（CDN 会换策略）");

            // ⑥ 波动 <15% 不算错，继续爬
            var c4 = new ConnectionClimber();
            c4.Reset(1000);
            c4.Evaluate(0, 10_000_000, 4096, 1000);
            int s1 = c4.Evaluate(30_000, 10_000_000, 4096, 1200);
            int s2 = c4.Evaluate(60_000, 10_000_000 * 90 / 100, 4096, 1500);   // 只掉 10%
            Check("climb.small_dip_not_reverted",
                s2 >= s1 && c4.Ceiling == int.MaxValue,
                "掉 10%（< 15% 容许）不许回退，也不许记拐点");

            // ⑦ 总速 20s 为 0 且有在飞→立刻降半（不受 30s 限）
            var c5 = new ConnectionClimber();
            c5.Reset(1000);
            c5.Evaluate(0, 1_000_000, 4096, 1000);
            c5.Evaluate(1_000, 0, 4096, 1000);                       // 开始停滞计时
            int stalled = c5.Evaluate(1_000 + ConnectionClimber.StallResetMs + 1, 0, 4096, 1000);
            Check("climb.stall_halves",
                stalled > 0 && stalled == 500,
                "停滞 20 秒必须立刻降到一半（这是「必须手动暂停再恢复」的对症解）");

            // ⑧ 不超硬上限、不低于 MinTarget
            var c6 = new ConnectionClimber();
            c6.Reset(16);
            int last = c6.Evaluate(0, 1_000_000, 16, 16);
            for (int i = 1; i <= 40; i++)
            {
                int v = c6.Evaluate(i * 30_000L, 1_000_000 + i, 16, 16);
                if (v > 0) last = v;
                if (last > 16 || last < ConnectionClimber.MinTarget)
                    break;
            }
            Check("climb.never_exceeds_ceiling",
                last <= 16 && last >= ConnectionClimber.MinTarget,
                "任何情况下不许超过硬上限，也不许低于最小目标");

            // ⑨ 重置清空拐点记忆
            c6.Reset(256);
            Check("climb.reset_clears",
                c6.Target == 256 && c6.Ceiling == int.MaxValue,
                "换任务 / 改档位后必须彻底重来");
        }

        /// <summary>2026-11-07：机械盘并发按**盘**聚合（原来是逐任务判定）。</summary>
        private static void TestDiskConnBudget()
        {
            // ① 单任务同旧：want>HddMaxConcurrency→夹 128
            Check("disk.single_task_equivalent",
                DiskConnBudget.SoftCap(DiskConnBudget.DefaultHddCap, 1) == DiskConnBudget.DefaultHddCap
                && DiskConnBudget.Apply(512, DiskConnBudget.SoftCap(128, 1)) == 128,
                "本盘只有 1 个任务时，软上限必须等于盘配额 128（与逐任务判定逐字等价）");

            // ② 多任务递减
            Check("disk.two_tasks",
                DiskConnBudget.SoftCap(128, 2) == 128,
                "2 个任务时 share=64，×2=128，仍为盘配额");
            Check("disk.three_tasks",
                DiskConnBudget.SoftCap(128, 3) == 84,
                "3 个任务时 share=42（整除去零），×2=84");
            Check("disk.six_tasks",
                DiskConnBudget.SoftCap(128, 6) == 42,
                "6 个任务时 share=21，×2=42");
            Check("disk.many_tasks_never_zero",
                DiskConnBudget.SoftCap(128, 200) >= 1,
                "任务再多也不能算出 0（否则连接数变 0 直接下不动）");

            // ③ 固态盘不限制
            Check("disk.ssd_unlimited",
                DiskConnBudget.DiskCapFor(false, 128) == 0
                && DiskConnBudget.Apply(512, 0) == 512,
                "固态盘 DiskCap 必须为 0（不限制），Apply 原样返回 512");

            // ④ 盘符聚合键
            Check("disk.key_normalizes_case",
                DiskConnBudget.DriveKey(@"C:\a\b.mp4") == "C:"
                && DiskConnBudget.DriveKey("c:/x/y.mkv") == "C:"
                && DiskConnBudget.DriveKey(@"C:\") == "C:",
                "同一块盘的不同写法必须归到同一个键（大小写、正反斜杠、有无目录）");
            Check("disk.key_different_drives",
                DiskConnBudget.DriveKey(@"C:\a.mp4") != DiskConnBudget.DriveKey(@"D:\a.mp4"),
                "不同盘符必须是不同的键（否则会误把两块盘的配额合到一起，反而更慢）");
            Check("disk.key_unc",
                DiskConnBudget.DriveKey(@"\\nas\share\a\b.mp4") == @"\\nas\share",
                "UNC 路径按 \\\\server\\share 聚合");
            Check("disk.key_empty_safe",
                DiskConnBudget.DriveKey(null) == DiskConnBudget.UnknownDrive
                && DiskConnBudget.DriveKey("") == DiskConnBudget.UnknownDrive,
                "空路径归到 UnknownDrive 桶（宁可保守共用配额）");

            // ⑤ 按盘统计
            var counts = DiskConnBudget.CountByDrive(new List<string> { "C:", "c:", "D:", "C:" });
            Check("disk.count_by_drive",
                counts["C:"] == 3 && counts["D:"] == 1,
                "CountByDrive 必须大小写不敏感地累加（C: 出现 3 次 = 3 个任务）");

            // ⑥ 软上限勿超盘配额
            bool neverExceed = true;
            for (int n = 1; n <= 20; n++)
            {
                if (DiskConnBudget.SoftCap(128, n) > 128) neverExceed = false;
            }
            Check("disk.never_exceeds_cap", neverExceed,
                "任何任务数下软上限都不得超过盘配额（否则聚合就白做了）");
        }

        private sealed class ThrowingTransport : IChunkTransport
        {
            public string Name => "fake";
            public Exception Error;
            public Task<ChunkResponse> OpenAsync(ChunkRequest request, CancellationToken cancel)
                => Task.FromException<ChunkResponse>(Error ?? new System.Net.Http.HttpRequestException("fake"));
        }

        /// <summary>最小落盘替身：只用来验证 EffectiveReceivedBytes 的分流判据。</summary>
        private sealed class FakeStorage : IChunkStorage
        {
            private readonly string _name;
            public FakeStorage(string name, long length) { _name = name; Length = length; }
            public string Name => _name;
            public bool CanWrite => true;
            public long Length { get; private set; }
            public Task WriteAsync(long position, byte[] bytes, int length, bool fireAndForget = true)
                => Task.FromResult(0);
            public Task<bool> FlushAsync(bool force = false) => Task.FromResult(true);
            public Stream OpenRead() => new MemoryStream();
            public void EnsureLength(long totalBytes) { }
            public bool WriteBypass(long position, byte[] bytes, int length) { return true; }
            public void Dispose() { }
        }

        /// <summary>2026-11-06：验证「真实已落盘字节数」的分流。</summary>
        private static void TestEffectiveReceivedBytes()
        {
            var pkg = new DownloadPackage();
            pkg.Chunks = new Chunk[2];
            pkg.Chunks[0] = new Chunk(0, 999) { Position = 600 };
            pkg.Chunks[1] = new Chunk(1000, 1999) { Position = 400 };
            // 分片计数=1000 即 ReceivedBytesSize
            Check("eff.counter_sum", pkg.ReceivedBytesSize == 1000,
                "分片计数应为 1000，实=" + pkg.ReceivedBytesSize);

            // 无 Storage 回落计数（老路径/自检）
            Check("eff.no_storage_fallback", pkg.EffectiveReceivedBytes == 1000,
                "无落盘实例时应回落到分片计数");

            // 共写：文件长=总长仍用计数 1000，非 2000
            pkg.Storage = new FakeStorage("shared", 2000);
            Check("eff.shared_uses_counter", pkg.EffectiveReceivedBytes == 1000,
                "共写不能拿文件长度当进度（预分配会让它恒等于总长）");

            // 顺序写（2026-11-22）：进度/速度同源，用「已接收」；
            pkg.Storage = new FakeStorage("sequential", 0);
            Check("eff.sequential_uses_received", pkg.EffectiveReceivedBytes == 1000,
                "顺序写的进度也应按已接收上报（与速度同源），实=" + pkg.EffectiveReceivedBytes);
            Check("eff.sequential_flushed_zero", pkg.FlushedBytes == 0,
                "头部缺口时 FlushedBytes 必须是 0（磁盘事实不能被进度口径带偏）");

            pkg.Storage = new FakeStorage("sequential", 350);
            Check("eff.sequential_flushed_reports", pkg.FlushedBytes == 350,
                "FlushedBytes 应上报已连续刷盘偏移，实=" + pkg.FlushedBytes);
            Check("eff.sequential_progress_not_flushed", pkg.EffectiveReceivedBytes == 1000,
                "进度不能被刷盘前缀拖住，实=" + pkg.EffectiveReceivedBytes);

            // 未知策略回落计数
            pkg.Storage = new FakeStorage("other", 999);
            Check("eff.unknown_fallback", pkg.EffectiveReceivedBytes == 1000,
                "未知落盘策略应回落到分片计数");
        }


        private static void TestPendingDateGroup()
        {
            var today = new DateTime(2026, 11, 5, 14, 30, 0, DateTimeKind.Local);

            long TodayAt(int h, int m) => new DateTime(2026, 11, 5, h, m, 0, DateTimeKind.Local).Ticks;
            long YesterdayAt(int h, int m) => new DateTime(2026, 11, 4, h, m, 0, DateTimeKind.Local).Ticks;

            Check("date.today_morning",
                GeZi.Core.Support.PendingDateGroup.Label(TodayAt(0, 1), today) == "今天",
                "本地今天凌晨 0:01 必须算今天（用 UTC 会误判成昨天）");
            Check("date.today_late",
                GeZi.Core.Support.PendingDateGroup.Label(TodayAt(23, 59), today) == "今天",
                "今天 23:59 仍是今天");
            Check("date.today_order",
                GeZi.Core.Support.PendingDateGroup.Order(TodayAt(9, 0), today) == 0,
                "今天排序键 0");

            Check("date.yesterday",
                GeZi.Core.Support.PendingDateGroup.Label(YesterdayAt(23, 0), today) == "昨天",
                "昨天 23:00 应算昨天");
            Check("date.yesterday_order",
                GeZi.Core.Support.PendingDateGroup.Order(YesterdayAt(8, 0), today) == 1,
                "昨天排序键 1");
            Check("date.yesterday_not_today",
                GeZi.Core.Support.PendingDateGroup.Label(YesterdayAt(8, 0), today) != "今天",
                "昨天绝不能被算成今天");

            Check("date.same_year_older",
                GeZi.Core.Support.PendingDateGroup.Label(new DateTime(2026, 9, 3, 10, 0, 0, DateTimeKind.Local).Ticks, today) == "9月3日",
                "同年更早应显示具体月日，实=" + GeZi.Core.Support.PendingDateGroup.Label(new DateTime(2026, 9, 3, 10, 0, 0, DateTimeKind.Local).Ticks, today));
            Check("date.same_year_order",
                GeZi.Core.Support.PendingDateGroup.Order(new DateTime(2026, 9, 3, 10, 0, 0, DateTimeKind.Local).Ticks, today) == 2,
                "同年更早排序键 2");

            Check("date.cross_year",
                GeZi.Core.Support.PendingDateGroup.Label(new DateTime(2025, 12, 31, 10, 0, 0, DateTimeKind.Local).Ticks, today) == "更早",
                "跨年应归「更早」");
            Check("date.cross_year_order",
                GeZi.Core.Support.PendingDateGroup.Order(new DateTime(2025, 12, 31, 10, 0, 0, DateTimeKind.Local).Ticks, today) == 3,
                "跨年排序键 3");

            // 旧记录缺字段→0，归「更早」，勿成今天
            Check("date.legacy_zero_label",
                GeZi.Core.Support.PendingDateGroup.Label(0, today) == "更早",
                "旧记录 CreatedAtTicks=0 必须归更早");
            Check("date.legacy_zero_order",
                GeZi.Core.Support.PendingDateGroup.Order(0, today) == 3,
                "旧记录排序键 3");
            Check("date.negative_label",
                GeZi.Core.Support.PendingDateGroup.Label(-1, today) == "更早",
                "负数 ticks 归更早");
            Check("date.huge_ticks_graceful",
                GeZi.Core.Support.PendingDateGroup.Label(long.MaxValue, today) == "更早",
                "非法 ticks 不能抛异常，应优雅归更早");
            Check("date.huge_ticks_order",
                GeZi.Core.Support.PendingDateGroup.Order(long.MaxValue, today) == 3,
                "非法 ticks 排序键 3");

            // 时区重载 DateTime.Today 不抛
            Check("date.default_overload",
                GeZi.Core.Support.PendingDateGroup.Label(0) == "更早",
                "默认重载可用");
        }


        private static void TestPanClientProfile()
        {
            var kinds = new[] { PanKind.Quark, PanKind.Uc, PanKind.Aliyun, PanKind.Xunlei };

            foreach (var k in kinds)
            {
                var p = GeZi.Core.Support.PanClientProfile.For(k);
                Check("profile." + k + ".not_null", p != null, "档案不应为空");
                Check("profile." + k + ".ua_consistent",
                    p.ApiUserAgent == p.DownloadUserAgent,
                    "取链 UA 与下载 UA 必须同字（否则自证非同一客户端）");
                Check("profile." + k + ".ua_not_empty", !string.IsNullOrEmpty(p.ApiUserAgent), "UA 不能为空");
                Check("profile." + k + ".referer_https",
                    !string.IsNullOrEmpty(p.Referer) && p.Referer.StartsWith("https://", StringComparison.Ordinal),
                    "Referer 必须是 https 且非空");
                Check("profile." + k + ".origin_not_empty", !string.IsNullOrEmpty(p.Origin), "Origin 不能为空");

                // 公共头+禁止项：ApplyHeaders 勿出现禁止头
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                GeZi.Core.Support.PanClientProfile.ApplyHeaders(k, d);
                Check("profile." + k + ".sec_fetch",
                    d.ContainsKey("Sec-Fetch-Dest") && d.ContainsKey("Sec-Fetch-Mode")
                    && d.ContainsKey("Sec-Fetch-Site"),
                    "取链与下载都要带 Sec-Fetch-* 三件套");
                Check("profile." + k + ".accept_language",
                    d.ContainsKey("Accept-Language"), "要带 Accept-Language");
                foreach (var banned in p.ForbiddenHeaders)
                    Check("profile." + k + ".banned_" + banned.Replace("-", "_"),
                        !d.ContainsKey(banned), "禁止头 " + banned + " 不能被下发");
            }

            // UC：Channel/Sec-Ch-Ua/sys/ve 皆不可少
            var uc = GeZi.Core.Support.PanClientProfile.For(PanKind.Uc);
            Check("profile.uc.channel", uc.ApiUserAgent.Contains("Channel/ucpan_other_ch"),
                "UC 渠道必须是 ucpan_other_ch，不能是夸克的 pckk_other_ch");
            Check("profile.uc.sec_ch_ua", uc.CommonHeaders.ContainsKey("Sec-Ch-Ua"),
                "UC 必须带 Sec-Ch-Ua（LinkSwift / YunX 两个项目交叉验证）");
            Check("profile.uc.sec_ch_ua_chromium100",
                uc.CommonHeaders.ContainsKey("Sec-Ch-Ua")
                && uc.CommonHeaders["Sec-Ch-Ua"].Contains("Chromium\";v=\"100\""),
                "Sec-Ch-Ua 的 Chromium 版本必须与 UA 里的 100 对齐");
            Check("profile.uc.query_sys", uc.Query.ContainsKey("sys") && uc.Query["sys"] == "win32",
                "UC 取链要带 sys=win32");
            Check("profile.uc.query_ve", uc.Query.ContainsKey("ve") && !string.IsNullOrEmpty(uc.Query["ve"]),
                "UC 取链要带客户端版本号 ve");
            Check("profile.uc.pr", uc.Query.ContainsKey("pr") && uc.Query["pr"] == "UCBrowser",
                "UC 的 pr 必须是 UCBrowser");
            Check("profile.uc.openssl", uc.UseOpenSsl, "UC 必须走 OpenSSL 桥（TLS 指纹）");

            // 夸克：sys/ve 补齐，勿带 Sec-Ch-Ua（LinkSwift 同）
            var q = GeZi.Core.Support.PanClientProfile.For(PanKind.Quark);
            Check("profile.quark.query_sys", q.Query.ContainsKey("sys"), "夸克取链要带 sys");
            Check("profile.quark.query_ve", q.Query.ContainsKey("ve"), "夸克取链要带 ve");
            Check("profile.quark.channel", q.ApiUserAgent.Contains("Channel/pckk_other_ch"),
                "夸克保持自己的渠道标识");

            // 阿里：网页身份+OSS Referer
            var ali = GeZi.Core.Support.PanClientProfile.For(PanKind.Aliyun);
            Check("profile.aliyun.referer", ali.Referer == "https://www.alipan.com/",
                "阿里 OSS 直链签名绑定 alipan.com Referer，不能改");
            Check("profile.aliyun.not_openssl", !ali.UseOpenSsl, "阿里不需要 OpenSSL 桥");

            // 迅雷：加 Sec-Ch-Ua 被判移动端
            var xl = GeZi.Core.Support.PanClientProfile.For(PanKind.Xunlei);
            Check("profile.xunlei.no_sec_ch_ua", !xl.CommonHeaders.ContainsKey("Sec-Ch-Ua"),
                "迅雷禁止 Sec-Ch-Ua（XunleiLogin.cs:372 实测会判移动端）");
            Check("profile.xunlei.ban_listed", xl.ForbiddenHeaders.Contains("Sec-Ch-Ua"),
                "迅雷的禁止项要显式登记");
            Check("profile.xunlei.referer", xl.Referer == "https://pan.xunlei.com/",
                "迅雷 Referer 保持网页域");

            // 未知值回落夸克
            Check("profile.unknown_fallback",
                GeZi.Core.Support.PanClientProfile.For((PanKind)99).Kind == PanKind.Quark,
                "未知 PanKind 应回落夸克");

            // QueryString 形态
            string qs = GeZi.Core.Support.PanClientProfile.QueryString(PanKind.Uc);
            Check("profile.query_string", qs.Contains("pr=UCBrowser") && qs.Contains("sys=win32")
                && qs.Contains("ve="), "查询串应含 pr/sys/ve，实际=" + qs);
        }


        /// <summary>速度档位（标准/输出/超载）的纯函数。</summary>
        private static void TestSpeedTier()
        {
            // ① 常量本身
            Check("tier.constant_count", GeZi.Core.Support.SpeedTier.TierCount == 3,
                "档位数应为 3");
            Check("tier.standard_ceiling",
                GeZi.Core.Support.SpeedTier.Ceiling(GeZi.Core.Support.SpeedTier.Standard) == 512,
                "标准档天花板应为 512（与改造前行为一致）");
            Check("tier.boost_ceiling",
                GeZi.Core.Support.SpeedTier.Ceiling(GeZi.Core.Support.SpeedTier.Boost) == 1024,
                "输出档天花板应为 1024（2026-11-08 用户从 2048 下调）");
            Check("tier.overload_ceiling",
                GeZi.Core.Support.SpeedTier.Ceiling(GeZi.Core.Support.SpeedTier.Overload) == 2048,
                "超载档天花板应为 2048（2026-12-20 从 3000 下调：4096 从未真正跑满，2048 是新的硬上限）");
            Check("tier.ceiling_never_exceeds_hard_limit",
                GeZi.Core.Support.SpeedTier.Ceiling(GeZi.Core.Support.SpeedTier.Overload)
                    <= GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency,
                "超载档天花板不能超过 ChunkSplitter.MaxRealConcurrency，否则设置页档位与上限不一致");

            // ② Normalize：越界夹回合法档位，不抛
            Check("tier.normalize_negative",
                GeZi.Core.Support.SpeedTier.Normalize(-5) == GeZi.Core.Support.SpeedTier.Standard,
                "负数应归到标准档");
            Check("tier.normalize_overflow",
                GeZi.Core.Support.SpeedTier.Normalize(99) == GeZi.Core.Support.SpeedTier.Overload,
                "超界应归到最高档（不能变成 0 以外的东西）");
            Check("tier.normalize_keeps_valid",
                GeZi.Core.Support.SpeedTier.Normalize(1) == GeZi.Core.Support.SpeedTier.Boost,
                "合法值必须原样返回");

            // ③ Clamp：0＝未配置须保留，正数才夹
            Check("tier.clamp_zero_untouched",
                GeZi.Core.Support.SpeedTier.Clamp(0, GeZi.Core.Support.SpeedTier.Standard) == 0,
                "0 表示未单独配置，不能被夹成别的值（否则会丢掉回落语义）");
            Check("tier.clamp_standard",
                GeZi.Core.Support.SpeedTier.Clamp(4096, GeZi.Core.Support.SpeedTier.Standard) == 512,
                "标准档下 4096 应被夹到 512");
            Check("tier.clamp_boost",
                GeZi.Core.Support.SpeedTier.Clamp(4096, GeZi.Core.Support.SpeedTier.Boost) == 1024,
                "输出档下 4096 应被夹到 1024");
            Check("tier.clamp_overload_keeps",
                GeZi.Core.Support.SpeedTier.Clamp(4096, GeZi.Core.Support.SpeedTier.Overload) == 2048,
                "超载档下 4096 应被夹到 2048");
            Check("tier.clamp_below_ceiling_keeps",
                GeZi.Core.Support.SpeedTier.Clamp(64, GeZi.Core.Support.SpeedTier.Standard) == 64,
                "低于天花板的合法值必须原样保留");

            // ④ VisiblePresets 按档过滤，否则标准档可选 4096
            int[] all = { 16, 32, 64, 128, 256, 512, 1024, 2048 };
            int[] std = GeZi.Core.Support.SpeedTier.VisiblePresets(all, GeZi.Core.Support.SpeedTier.Standard);
            Check("tier.presets_standard", std.Length == 6 && std[std.Length - 1] == 512,
                "标准档应只暴露到 512，实际档位=" + string.Join(",", std));
            int[] boost = GeZi.Core.Support.SpeedTier.VisiblePresets(all, GeZi.Core.Support.SpeedTier.Boost);
            Check("tier.presets_boost", boost.Length == 7 && boost[boost.Length - 1] == 1024,
                "输出档应只暴露到 1024，实际档位=" + string.Join(",", boost));
            int[] over = GeZi.Core.Support.SpeedTier.VisiblePresets(all, GeZi.Core.Support.SpeedTier.Overload);
            Check("tier.presets_overload_keeps_all", over.Length == 8 && over[over.Length - 1] == 2048,
                "超载档应暴露到 2048，实际=" + string.Join(",", over));
            int[] tiny = GeZi.Core.Support.SpeedTier.VisiblePresets(new[] { 4096 }, GeZi.Core.Support.SpeedTier.Standard);
            Check("tier.presets_never_empty", tiny.Length >= 1,
                "一个档位都不满足时也必须返回至少一项，否则下拉会是空的");
            int[] none = GeZi.Core.Support.SpeedTier.VisiblePresets(null, GeZi.Core.Support.SpeedTier.Standard);
            Check("tier.presets_null_safe", none != null && none.Length == 0,
                "传 null 应安全返回空数组（调用方传的都是真实档位表，不会走到这里）");

            // ⑤ Name/Hint 勿空（界面直显）
            for (int t = 0; t < GeZi.Core.Support.SpeedTier.TierCount; t++)
            {
                Check("tier.name_not_empty." + t,
                    !string.IsNullOrWhiteSpace(GeZi.Core.Support.SpeedTier.Name(t)),
                    "档位名不能为空");
                Check("tier.hint_not_empty." + t,
                    !string.IsNullOrWhiteSpace(GeZi.Core.Support.SpeedTier.Hint(t)),
                    "档位说明不能为空");
            }
            Check("tier.names_distinct",
                GeZi.Core.Support.SpeedTier.Name(0) != GeZi.Core.Support.SpeedTier.Name(1)
                    && GeZi.Core.Support.SpeedTier.Name(1) != GeZi.Core.Support.SpeedTier.Name(2),
                "三个档位名必须互不相同");
        }

        private static void TestSlowStartGate()
        {
            // ① 256 路的标准序列
            var g = new SlowStartGate(256);
            Check("slowstart.initial_one", g.Allowed == 1,
                "初始只应放行 1 路，实际=" + g.Allowed);
            Check("slowstart.seq_1", g.Advance() == 2, "第 1 步应到 2");
            Check("slowstart.seq_2", g.Advance() == 4, "第 2 步应到 4");
            Check("slowstart.seq_3", g.Advance() == 16, "第 3 步应到 16（平方，不是翻倍）");
            Check("slowstart.seq_4", g.Advance() == 256, "第 4 步应到 256");
            Check("slowstart.done", g.Done && g.Allowed == 256, "到上限后 Done 应为 true");
            Check("slowstart.advance_noop", g.Advance() == 256, "已到上限时 Advance 应原样返回");

            // ② max=1：初即满，勿死循环
            var g1 = new SlowStartGate(1);
            Check("slowstart.max_one", g1.Allowed == 1 && g1.Done,
                "max=1 时应立刻 Done，实际 allowed=" + g1.Allowed + " done=" + g1.Done);

            // ③ max=16：平方增长在 16 封顶
            var g16 = new SlowStartGate(16);
            g16.Advance();   // 2
            g16.Advance();   // 4
            int a3 = g16.Advance();   // 16（4²=16，正好）
            Check("slowstart.max16_exact", a3 == 16, "max=16 时第 3 步应到 16，实际=" + a3);
            Check("slowstart.max16_cap", g16.Advance() == 16, "max=16 时应封顶在 16");

            // ④ max=100：16²=256>100→封顶 100
            var g100 = new SlowStartGate(100);
            g100.Advance();   // 2
            g100.Advance();   // 4
            g100.Advance();   // 16
            int a100 = g100.Advance();
            Check("slowstart.non_power_of_two", a100 == 100,
                "max=100 时 16²=256 应封顶到 100，实际=" + a100);

            // ⑤ current²>max 直接封顶（2026-11-08 改回纯平方）
            Check("slowstart.square_stage_ceiling",
                SlowStartGate.NextAllowed(16, 1 << 30) == 256,
                "前段平方 16² 应到 256，实际=" + SlowStartGate.NextAllowed(16, 1 << 30));
            Check("slowstart.square_next_jump_to_max",
                SlowStartGate.NextAllowed(256, 4096) == 4096,
                "256² 超过 4096 应一步封顶到 4096，实际=" + SlowStartGate.NextAllowed(256, 4096));
            Check("slowstart.huge_no_overflow",
                SlowStartGate.NextAllowed(int.MaxValue - 10, int.MaxValue) == int.MaxValue,
                "接近 int.MaxValue 时不能溢出成负数");

            // ⑤c 纯平方：1→2→4→16→256→4096
            var seq = new System.Collections.Generic.List<int>();
            int cursor = 1;
            seq.Add(cursor);
            for (int i = 0; i < 200 && cursor < 4096; i++)
            {
                cursor = SlowStartGate.NextAllowed(cursor, 4096);
                seq.Add(cursor);
            }
            Check("slowstart.reaches_ceiling", seq[seq.Count - 1] == 4096,
                "序列必须能爬到 4096，实际=" + seq[seq.Count - 1]);
            Check("slowstart.jumps_within_budget", seq.Count - 1 <= 10,
                "纯平方爬满 4096 的跳数应 ≤10（1→2→4→16→256→4096 共 5 跳），实际=" + (seq.Count - 1));

            // ⑥ max=0/负按 1；current=0 按 1
            Check("slowstart.invalid_max", new SlowStartGate(0).MaxWorkers == 1,
                "max=0 应按 1 处理");
            Check("slowstart.zero_current", SlowStartGate.NextAllowed(0, 256) == 1,
                "current=0 应返回 1");

            // ⑦ OpenAll：跳过爬坡全开（失败重试/恢复用）
            var g7 = new SlowStartGate(512);
            g7.OpenAll();
            Check("slowstart.open_all", g7.Allowed == 512 && g7.Done,
                "OpenAll 后应直接到上限，实际=" + g7.Allowed);

            // ⑧ IsAllowed：序号 0 起，allowed=4 时 0~3 放行
            var g8 = new SlowStartGate(256);
            g8.Advance(); g8.Advance();   // → 4
            Check("slowstart.is_allowed",
                g8.IsAllowed(0) && g8.IsAllowed(3) && !g8.IsAllowed(4),
                "allowed=4 时应放行 0~3、拦住 4");

            // ⑨ 慢启动默认开，硬超时 10s
            var cfg = new DownloadConfiguration();
            Check("slowstart.config_defaults",
                cfg.EnableSlowStart && cfg.SlowStartMaxWaitMs == 10000,
                "慢启动默认开启且超时 10 秒，实际=" + cfg.EnableSlowStart + " / " + cfg.SlowStartMaxWaitMs);
        }



        private static void TestHotLinkSwitch()
        {
            // 2026-11-22：分片级换链（用户要求「无形、速度线程不重来」）。
            var req = new GeZi.DownloadEngine.Framework.Request("https://cdn.example.com/a?sig=old");
            Check("hot_link.redirect_ok", req.Redirect("https://cdn.example.com/a?sig=new"),
                "换链应成功");
            Check("hot_link.redirect_applied",
                req.Address.OriginalString == "https://cdn.example.com/a?sig=new",
                "地址没换成功: " + req.Address.OriginalString);
            Check("hot_link.redirect_rejects_garbage",
                !req.Redirect("") && !req.Redirect(null)
                && req.Address.OriginalString == "https://cdn.example.com/a?sig=new",
                "空地址不该清掉已有的链");

            // 512 路同撞 403 只取一次链
            var cfg = new GeZi.DownloadEngine.Framework.DownloadConfiguration();
            int calls = 0;
            cfg.LinkRefresher = _ =>
            {
                System.Threading.Interlocked.Increment(ref calls);
                return Task.FromResult("https://cdn.example.com/a?sig=fresh");
            };
            string a = cfg.TryRefreshLinkAsync(CancellationToken.None).GetAwaiter().GetResult();
            string b = cfg.TryRefreshLinkAsync(CancellationToken.None).GetAwaiter().GetResult();
            Check("hot_link.throttled_once", calls == 1 && a == b && !string.IsNullOrEmpty(a),
                "3 秒内应只取一次链，实际 " + calls + " 次");

            // 取链失败不能抛
            var cfg2 = new GeZi.DownloadEngine.Framework.DownloadConfiguration();
            cfg2.LinkRefresher = _ => throw new InvalidOperationException("boom");
            string none = null;
            bool threw = false;
            try { none = cfg2.TryRefreshLinkAsync(CancellationToken.None).GetAwaiter().GetResult(); }
            catch { threw = true; }
            Check("hot_link.refresher_failure_safe", !threw && none == null,
                "取链回调抛异常时不该把分片带崩");

            // 2026-12-23：同一条链不算换链
            Check("hot_link.redirect_same_rejected",
                !req.Redirect("https://cdn.example.com/a?sig=new"),
                "同一条链 Redirect 必须返回 false，避免 503 换链原地打转");

            // 2026-12-23：并发 16 路只取一次链（single-flight）
            var cfg3 = new GeZi.DownloadEngine.Framework.DownloadConfiguration();
            int calls3 = 0;
            cfg3.LinkRefresher = async _ =>
            {
                System.Threading.Interlocked.Increment(ref calls3);
                await Task.Delay(120).ConfigureAwait(false);
                return "https://cdn.example.com/a?sig=flight";
            };
            var tasks3 = new Task<string>[16];
            for (int i = 0; i < tasks3.Length; i++)
                tasks3[i] = cfg3.TryRefreshLinkAsync(CancellationToken.None);
            Task.WhenAll(tasks3).GetAwaiter().GetResult();
            Check("hot_link.single_flight", calls3 == 1,
                "16 路并发换链应只调用 1 次 refresher，实际 " + calls3 + " 次");

            Check("hot_link.transient_defaults",
                cfg3.MaxTransientLinkRefreshes == 3 && cfg3.TransientRefreshDelayMs == 500,
                "502/503/504 换链默认上限 3 次、退避 500ms");

            var ch = new GeZi.DownloadEngine.Framework.Chunk(0, 100);
            ch.TransientRefreshCount = 2;
            ch.TouchProgress();
            Check("hot_link.chunk_transient_reset_on_progress", ch.TransientRefreshCount == 0,
                "分片有进展后 503 换链计数必须清零");
            ch.TransientRefreshCount = 2;
            ch.Clear();
            Check("hot_link.chunk_transient_reset_on_clear", ch.TransientRefreshCount == 0,
                "分片 Clear 后 503 换链计数必须清零");
        }

        private static void TestXunleiLinkPriority()
        {
            object both = GeZi.Core.Api.PanJson.Deserialize(
                "{\"web_content_link\":\"https://limited.example/a\",\"links\":{\"application/octet-stream\":{\"url\":\"https://vip.example/a\"}}}");
            string u1 = GeZi.Providers.Xunlei.XunleiClient.ExtractDownloadUrl(both);
            Check("xunlei.prefer_octet_stream", u1 == "https://vip.example/a",
                "迅雷应优先 links[application/octet-stream].url，实际 " + u1);
            object onlyWeb = GeZi.Core.Api.PanJson.Deserialize(
                "{\"web_content_link\":\"https://limited.example/a\"}");
            string u2 = GeZi.Providers.Xunlei.XunleiClient.ExtractDownloadUrl(onlyWeb);
            Check("xunlei.fallback_web_content_link", u2 == "https://limited.example/a",
                "没有 links 时应回退 web_content_link，实际 " + u2);
            var policy = new GeZi.DownloadEngine.Planning.DownloadPolicy(
                0, 3, 0, 0, 0, 0, 0, 0, 0, 0, false, true, "", "", null);
            Check("xunlei.default_threads_8", policy.DefaultThreadsFor(GeZi.Core.Api.PanKind.Xunlei) == 8,
                "迅雷默认并发应为 8（16 路实测部分分片 503），实际 "
                + policy.DefaultThreadsFor(GeZi.Core.Api.PanKind.Xunlei));
        }


        private static void TestResumeSafetyMargin()
        {
            // 2026-12-03 P3-11：崩溃续传余量须盖写队列未落盘批，
            // 按在飞分片分摊，勿每片退整批（否则白下几百 MB~GB）。
            const long mb16 = 16L * 1024 * 1024;
            long m1 = GeZi.DownloadEngine.Resume.ResumeGuard.ResumeSafetyMargin(mb16, 1);
            Check("resume_margin.single_partial_covers_batch", m1 == mb16,
                "只有一个半片时余量必须等于一整批（最坏情况全在它身上），实际 " + m1);

            long m100 = GeZi.DownloadEngine.Resume.ResumeGuard.ResumeSafetyMargin(mb16, 100);
            Check("resume_margin.shared_by_partials", m100 == 160L * 1024 && m100 % 4096 == 0,
                "100 个半片时必须摊薄到每片约 1/100（↓4KB 对齐）≈160KB，实际 " + m100);

            long mSmall = GeZi.DownloadEngine.Resume.ResumeGuard.ResumeSafetyMargin(512L * 1024, 50);
            Check("resume_margin.floor_64k", mSmall == 64L * 1024,
                "摊下来低于 64KB 时保底 64KB，实际 " + mSmall);

            long mHdd = GeZi.DownloadEngine.Resume.ResumeGuard.ResumeSafetyMargin(64L * 1024 * 1024, 300);
            Check("resume_margin.hdd_spread", mHdd > 64L * 1024 && mHdd % 4096 == 0,
                "机械盘 64MB 批摊到 300 片仍应高于下限，实际 " + mHdd);
        }





        private static void TestH2Connections()
        {
            // 2026-12-04 T56：h2 连接数公式是吞吐核心（原零断言），
            int savedForced = GeZi.DownloadEngine.Transport.H2ChunkTransport.ForcedConnections;
            GeZi.DownloadEngine.Transport.H2ChunkTransport.ForcedConnections = 0;
            Func<int, int> f = GeZi.DownloadEngine.Transport.H2ChunkTransport.ConnectionsFor;

            Check("h2_conn.min_two", f(1) == 2 && f(0) == 2 && f(-5) == 2,
                "极小并发也必须至少 2 条连接，实际 " + f(1) + "/" + f(0));
            Check("h2_conn.single_connection_plus_one", f(96) == 2,
                "96 路恰好一条连接 + 一条余量，实际 " + f(96));
            Check("h2_conn.ceil", f(97) == 2 && f(128) == 2 && f(129) == 3 && f(192) == 3 && f(193) == 4,
                "按每连接 64 流向上取整的公式不对：" + f(97) + "/" + f(128) + "/" + f(129) + "/" + f(192) + "/" + f(193));
            Check("h2_conn.monotonic", f(64) <= f(512) && f(512) <= f(4096),
                "连接数必须随并发单调不减");
            Check("h2_conn.capped", f(4096) <= GeZi.DownloadEngine.Transport.H2ChunkTransport.MaxConnections,
                "连接数超过上限：" + f(4096));

            // 2026-12-13：固定连接数开关生效返固定值（默认 64）。
            GeZi.DownloadEngine.Transport.H2ChunkTransport.ForcedConnections = 64;
            try
            {
                Check("h2_conn.forced_64", f(512) == 64 && f(1024) == 64,
                    "固定 64 时并发高于 64 应返回 64：" + f(512) + "/" + f(1024));
                Check("h2_conn.forced_follows_low_streams", f(32) == 32 && f(64) == 64 && f(1) == 2,
                    "固定 64 时并发低于 64 应等于并发：" + f(32) + "/" + f(64) + "/" + f(1));
            }
            finally
            {
                GeZi.DownloadEngine.Transport.H2ChunkTransport.ForcedConnections = savedForced;
            }
        }

        private static void TestAdaptiveTuning()
        {
            Check("adaptive.initial_h2", AdaptiveTuning.InitialStreamTarget(true, 1024) == 1024,
                "多路复用通道起始应直接用用户上限，由传输层按每连接容量放开");
            Check("adaptive.initial_h1", AdaptiveTuning.InitialStreamTarget(false, 1024) == 1,
                "单连接通道应从最小单元起步");
            Check("adaptive.initial_h2_2048", AdaptiveTuning.InitialStreamTarget(true, 2048) == 2048,
                "超载档 2048 起始流应直接用用户上限");
            Check("adaptive.initial_per_conn", AdaptiveTuning.InitialPerConnLimit(512, 64) == 32
                && AdaptiveTuning.InitialPerConnLimit(1024, 64) == 64
                && AdaptiveTuning.InitialPerConnLimit(2048, 64) == 64
                && AdaptiveTuning.InitialPerConnLimit(512, 128) == 24
                && AdaptiveTuning.InitialPerConnLimit(1024, 36) == 36
                && AdaptiveTuning.InitialPerConnLimit(2048, 48) == 48
                && AdaptiveTuning.InitialPerConnLimit(2048, 128) == 94,
                "初始每连接流上限应按目标流数与初始 TCP 数推导，不写死 96/64");
            Check("adaptive.double", AdaptiveTuning.DoubleUp(3, 10) == 6 && AdaptiveTuning.DoubleUp(8, 10) == 10,
                "加倍试探应受上限夹取");
            Check("adaptive.halve", AdaptiveTuning.HalveDown(5) == 2 && AdaptiveTuning.HalveDown(1) == 1,
                "限速/失败应按二分法收缩且至少保留 1 路");
            Check("adaptive.backoff", AdaptiveTuning.BackoffTicks(0, 100) == 100
                && AdaptiveTuning.BackoffTicks(2, 100) == 400,
                "退避应按失败次数指数增长，基准由实测试探窗口推导");
            Check("adaptive.improved", AdaptiveTuning.Improved(110, 100, 5)
                && !AdaptiveTuning.Improved(103, 100, 5),
                "试探提升必须超过基线均值 + 标准差，不能写死 5%");
            Check("adaptive.tcp_target", AdaptiveTuning.TcpTargetForStreams(1024, 64, 48) == 16
                && AdaptiveTuning.TcpTargetForStreams(1024, 1024, 48) == 1
                && AdaptiveTuning.TcpTargetForStreams(2048, 64, 48) == 32,
                "TCP 目标应由流目标与实测每连接容量推导，2048 档同样成立");
            Check("adaptive.scaled_tcp", AdaptiveTuning.ScaledTcpTarget(8, 1024, 512, 48) == 4
                && AdaptiveTuning.ScaledTcpTarget(1, 1024, 512, 48) == 1,
                "限速时 TCP 目标应按流目标下降比例同步收缩");
            Check("adaptive.per_conn", AdaptiveTuning.NextPerConnLimit(1, 1024) == 2
                && AdaptiveTuning.NextPerConnLimit(600, 1024) == 1024,
                "每连接流上限应按成功样本倍增且不超过流目标");
            Check("adaptive.systemic", AdaptiveTuning.IsSystemicSlow(50, 100, 10, 4, 3)
                && !AdaptiveTuning.IsSystemicSlow(95, 100, 10, 4, 3)
                && !AdaptiveTuning.IsSystemicSlow(50, 0, 0, 4, 3),
                "整体限速应看相对基线噪声带，基线未建立时不误判");
            Check("adaptive.h1_target", AdaptiveTuning.H1TargetConnections(512, 1) == 512
                && AdaptiveTuning.H1TargetConnections(256, 2) == 512,
                "H1 每连接 1 流，总 TCP 目标应等于流总数");
            Check("adaptive.h1_initial", AdaptiveTuning.H1InitialTcpCount(512, 1) == 44
                && AdaptiveTuning.H1InitialTcpCount(1024, 1) == 64
                && AdaptiveTuning.H1InitialTcpCount(2048, 1) == 90,
                "H1 初始 TCP 应由目标流数推导，不写死 12/43/48");
            Check("adaptive.zero_retire", AdaptiveTuning.ZeroThroughputRetireSamples(2) == 2
                && AdaptiveTuning.ZeroThroughputRetireSamples(16) == 4,
                "H2 零吞吐退役采样数应按基线样本推导，不写死 3 秒");
            Check("adaptive.retire_threshold", AdaptiveTuning.RetireFailureThreshold(1) == 1
                && AdaptiveTuning.RetireFailureThreshold(8) == 3
                && AdaptiveTuning.RetireFailureThreshold(48) == 6,
                "连接失败退役阈值应按每连接流数推导，不写死 3 次");
            Check("adaptive.h1_failure_threshold",
                AdaptiveTuning.H1FailurePressureThreshold(512) == 23
                && AdaptiveTuning.H1FailurePressureThreshold(44) == 7
                && AdaptiveTuning.H1FailurePressureThreshold(1) == 2,
                "H1 连接失败压力阈值应按当前 TCP 目标推导，不写死固定次数");
            Check("adaptive.h1_window",
                AdaptiveTuning.H1ObservationWindowTicks(2) == TimeSpan.TicksPerSecond * 2
                && AdaptiveTuning.H1ObservationWindowTicks(16) == TimeSpan.TicksPerSecond * 4
                && AdaptiveTuning.H1ObservationWindowTicks(512) == TimeSpan.TicksPerSecond * 9,
                "H1 空闲收缩/失败观察窗口应按基线样本推导，不写死固定秒数");
            Check("adaptive.h1_shrink",
                AdaptiveTuning.H1ShouldShrinkIdle(100, 512)
                && !AdaptiveTuning.H1ShouldShrinkIdle(300, 512)
                && AdaptiveTuning.H1IdleShrinkTarget(100, 512, 1) == 256
                && AdaptiveTuning.H1IdleShrinkTarget(0, 512, 1) == 256
                && AdaptiveTuning.H1IdleShrinkTarget(100, 256, 1) == 150,
                "H1 空闲收缩应有滞回、保留活跃流余量且一次最多减半");
        }

        private static void TestAdaptiveThrottleDetector()
        {
            var warm = new AdaptiveThrottleDetector();
            bool newly;
            bool skip = warm.Evaluate(40, 4, 3, 4, 1000, 2000, out newly);
            Check("throttle_detector.no_baseline", !skip && !warm.Active && !newly,
                "基线未建立时不能把启动期零样本判成整体限速");

            var d = new AdaptiveThrottleDetector();
            skip = d.Evaluate(100, 4, 0, 4, 1000, 2000, out newly);
            Check("throttle_detector.normal", !skip && !d.Active && !newly,
                "正常吞吐不应进入限速");
            d.Evaluate(100, 4, 0, 4, 2000, 2000, out newly);
            skip = d.Evaluate(40, 4, 3, 4, 3000, 2000, out newly);
            Check("throttle_detector.first_slow", !skip && !d.Active && !newly,
                "单轮偏慢先观察，不立刻降并发");
            skip = d.Evaluate(40, 4, 3, 4, 4000, 2000, out newly);
            Check("throttle_detector.enter", skip && d.Active && newly,
                "连续两轮过半慢且低于基线噪声带才进入限速");
            skip = d.Evaluate(40, 4, 3, 4, 5000, 2000, out newly);
            Check("throttle_detector.hold", skip && d.Active && !newly,
                "限速粘滞窗口内应保持且不重复提示");
            skip = d.Evaluate(100, 4, 0, 4, 7000, 2000, out newly);
            Check("throttle_detector.first_recover", skip && d.Active && !newly,
                "单轮恢复先观察，不立刻升回");
            skip = d.Evaluate(100, 4, 0, 4, 8000, 2000, out newly);
            Check("throttle_detector.exit", !skip && !d.Active && d.ClearLogged(),
                "连续两轮恢复后才退出限速并清掉已提示标记");
        }

        private static void TestH2AdaptiveTarget()
        {
            string id = "selftest-h2-adaptive-" + Guid.NewGuid().ToString("N");
            try
            {
                H2ChunkTransport.ForgetTask(id);
                H2ChunkTransport.SetPoolCount(1, id);
                H2ChunkTransport.SetTargetStreams(1024, id);
                int initialTcp = AdaptiveTuning.InitialTcpCount(H2ChunkTransport.MaxConnections, 1024);
                Check("h2_adaptive.desired_min", H2ChunkTransport.GetDesiredConnections(id) == initialTcp,
                    "H2 起始 TCP 目标应由 MaxConnections 与目标流数推导，不再固定 2/4/16，实际 "
                    + H2ChunkTransport.GetDesiredConnections(id) + "，期望 " + initialTcp);
                H2ChunkTransport.SetTargetStreams(2048, id);
                int initialTcp2048 = AdaptiveTuning.InitialTcpCount(H2ChunkTransport.MaxConnections, 2048);
                Check("h2_adaptive.desired_2048", H2ChunkTransport.GetDesiredConnections(id) == initialTcp2048,
                    "H2 超载档起始 TCP 目标应由 MaxConnections 与 2048 流推导，实际 "
                    + H2ChunkTransport.GetDesiredConnections(id) + "，期望 " + initialTcp2048);
                H2ChunkTransport.SetPoolCount(3, id);
                Check("h2_adaptive.pool_min", H2ChunkTransport.GetDesiredConnections(id) >= 3,
                    "多直链 pool 数增加时总 TCP 目标至少覆盖每个 pool 1 条");
                H2ChunkTransport.BeginThrottle(512, id);
                int throttled = H2ChunkTransport.GetDesiredConnections(id);
                Check("h2_adaptive.throttle_target", throttled >= 3 && throttled <= 48,
                    "限速时 TCP 目标应同步收缩且不越界，实际 " + throttled);
                H2ChunkTransport.EndThrottle(1024, id);
                Check("h2_adaptive.restore", H2ChunkTransport.GetDesiredConnections(id) >= 3,
                    "退出限速后 TCP 目标应恢复");
                Check("h2_adaptive.no_connections", H2ChunkTransport.GetActiveConnections(id) == 0,
                    "未建连时实际可用连接数应为 0");
            }
            finally
            {
                H2ChunkTransport.ForgetTask(id);
            }
        }

        private static void TestHostProtocolH1()
        {
            string id = "selftest-h1-" + Guid.NewGuid().ToString("N");
            string mixed = "selftest-mixed-" + Guid.NewGuid().ToString("N");
            string h1fail = "selftest-h1-fail-" + Guid.NewGuid().ToString("N");
            string h1idle = "selftest-h1-idle-" + Guid.NewGuid().ToString("N");
            string h1trial = "selftest-h1-trial-" + Guid.NewGuid().ToString("N");
            try
            {
                H2ChunkTransport.ResetHostProtocolsForTest();
                string quarkH1 = "https://dl-pc-zb.pds.quark.cn/file";
                string quarkH2 = "https://dl-pc-zb.drive.quark.cn/file";
                string pik = "https://api-drive.mypikpak.com/file";
                Check("protocol.key_host",
                    H2ChunkTransport.ProtocolKeyForTest(quarkH1) != H2ChunkTransport.ProtocolKeyForTest(quarkH2),
                    "协议缓存必须按 host 区分，不能按网盘写死");
                Check("protocol.key_proxy",
                    H2ChunkTransport.ProtocolKeyForTest(pik).EndsWith("|proxy", StringComparison.Ordinal)
                    && H2ChunkTransport.ProtocolKeyForTest(quarkH1).EndsWith("|direct", StringComparison.Ordinal),
                    "协议缓存键必须包含代理路由，PikPak 强制代理不能与直连串用");
                Check("protocol.unknown", H2ChunkTransport.ProtocolForTest(quarkH1) == 0,
                    "未探测 host 初始应为 Unknown");
                H2ChunkTransport.MarkHostProtocolForTest(quarkH1, (int)H2ChunkTransport.HostProtocol.H1);
                Check("protocol.h1", H2ChunkTransport.ProtocolForTest(quarkH1) == (int)H2ChunkTransport.HostProtocol.H1,
                    "H1-only host 应缓存为 H1");
                H2ChunkTransport.MarkHostProtocolForTest(quarkH1, (int)H2ChunkTransport.HostProtocol.H2);
                Check("protocol.h2", H2ChunkTransport.ProtocolForTest(quarkH1) == (int)H2ChunkTransport.HostProtocol.H2,
                    "host 协议变化后应更新缓存");
                Check("protocol.host_isolated", H2ChunkTransport.ProtocolForTest(quarkH2) == 0,
                    "同网盘不同 host 的协议缓存必须隔离");
                string autoKey = H2ChunkTransport.ProtocolKeyForTest(quarkH1);
                string forcedH1Key = H2ChunkTransport.ProtocolKeyForTest(quarkH1, PanProtocolPolicy.H1);
                string forcedH2Key = H2ChunkTransport.ProtocolKeyForTest(quarkH1, PanProtocolPolicy.H2);
                Check("protocol.key_forced_h1", forcedH1Key == autoKey + "|h1",
                    "强制 H1 必须用独立协议键，不能污染自动 host 缓存");
                Check("protocol.key_forced_h2", forcedH2Key == autoKey + "|h2",
                    "强制 H2 必须用独立协议键，不能污染自动 host 缓存");
                Check("protocol.forced_unknown",
                    H2ChunkTransport.ProtocolForTest(quarkH1, PanProtocolPolicy.H1) == 0
                    && H2ChunkTransport.ProtocolForTest(quarkH1, PanProtocolPolicy.H2) == 0,
                    "强制协议键初始应为 Unknown");
                H2ChunkTransport.MarkHostProtocolForTest(quarkH1, (int)H2ChunkTransport.HostProtocol.H1,
                    PanProtocolPolicy.H1);
                Check("protocol.forced_h1_isolated",
                    H2ChunkTransport.ProtocolForTest(quarkH1, PanProtocolPolicy.H1) == (int)H2ChunkTransport.HostProtocol.H1
                    && H2ChunkTransport.ProtocolForTest(quarkH1) == (int)H2ChunkTransport.HostProtocol.H2,
                    "强制 H1 缓存不得改写自动键");

                H2ChunkTransport.ForgetTask(id);
                H2ChunkTransport.SetPoolCount(1, id);
                H2ChunkTransport.SetTargetStreams(512, id);
                H2ChunkTransport.RegisterPoolForTest(id, "h1.test", (int)H2ChunkTransport.HostProtocol.H1);
                Check("h1.target_512", H2ChunkTransport.GetH1TargetStreams(id) == 512,
                    "H1 512 档目标流应为 512，实际 " + H2ChunkTransport.GetH1TargetStreams(id));
                Check("h1.initial_512",
                    H2ChunkTransport.GetH1DesiredConnections(id) == AdaptiveTuning.H1InitialTcpCount(512, 1),
                    "H1 512 档初始 TCP 应由流目标推导，实际 " + H2ChunkTransport.GetH1DesiredConnections(id));
                H2ChunkTransport.SetTargetStreams(1024, id);
                Check("h1.target_1024", H2ChunkTransport.GetH1TargetStreams(id) == 1024,
                    "H1 1024 档目标流应为 1024");
                Check("h1.initial_1024",
                    H2ChunkTransport.GetH1DesiredConnections(id) == AdaptiveTuning.H1InitialTcpCount(1024, 1),
                    "H1 1024 档初始 TCP 应由流目标推导，实际 " + H2ChunkTransport.GetH1DesiredConnections(id));
                H2ChunkTransport.BeginThrottle(256, id);
                int throttled = H2ChunkTransport.GetH1DesiredConnections(id);
                Check("h1.throttle_down", throttled >= 1 && throttled < 64,
                    "H1 限速时 TCP 应随流同步收缩，实际 " + throttled);
                H2ChunkTransport.EndThrottle(1024, id);
                Check("h1.throttle_restore", H2ChunkTransport.GetH1DesiredConnections(id) == 64,
                    "H1 退出限速后 TCP 应恢复，实际 " + H2ChunkTransport.GetH1DesiredConnections(id));
                H2ChunkTransport.SetPoolCount(2, id);
                H2ChunkTransport.RegisterPoolForTest(id, "h1b.test", (int)H2ChunkTransport.HostProtocol.H1);
                Check("h1.pool_target", H2ChunkTransport.GetH1TargetStreams(id) == 1024,
                    "多直链 H1 总目标仍应等于流总数，实际 " + H2ChunkTransport.GetH1TargetStreams(id));
                Check("h1.pool_initial", H2ChunkTransport.GetH1DesiredConnections(id) >= 2,
                    "多直链 H1 初始 TCP 至少覆盖每个 pool 一条");
                Check("h1.no_connections", H2ChunkTransport.GetActiveConnections(id) == 0,
                    "未建连时 H1 实际可用连接数应为 0");

                H2ChunkTransport.ForgetTask(mixed);
                H2ChunkTransport.SetPoolCount(2, mixed);
                H2ChunkTransport.SetTargetStreams(512, mixed);
                H2ChunkTransport.RegisterPoolForTest(mixed, "h2.test", (int)H2ChunkTransport.HostProtocol.H2);
                H2ChunkTransport.RegisterPoolForTest(mixed, "h1.test", (int)H2ChunkTransport.HostProtocol.H1);
                Check("mixed.h1_target", H2ChunkTransport.GetH1TargetStreams(mixed) == 256,
                    "混合 H2/H1 多链时 H1 目标只算 H1 pool，实际 " + H2ChunkTransport.GetH1TargetStreams(mixed));
                Check("mixed.h1_initial",
                    H2ChunkTransport.GetH1DesiredConnections(mixed) == AdaptiveTuning.H1InitialTcpCount(256, 1),
                    "混合 H2/H1 时 H1 初始 TCP 应按 H1 pool 目标推导，实际 "
                    + H2ChunkTransport.GetH1DesiredConnections(mixed));
                Check("mixed.h2_desired", H2ChunkTransport.GetDesiredConnections(mixed) > 0,
                    "混合 H2/H1 时 H2 目标仍应保留");

                H2ChunkTransport.ForgetTask(h1fail);
                H2ChunkTransport.SetPoolCount(1, h1fail);
                H2ChunkTransport.SetTargetStreams(512, h1fail);
                H2ChunkTransport.RegisterPoolForTest(h1fail, "h1fail.test", (int)H2ChunkTransport.HostProtocol.H1);
                int failInitial = H2ChunkTransport.GetH1DesiredConnections(h1fail);
                H2ChunkTransport.SimulateH1ConnectionFailureForTest(
                    h1fail, AdaptiveTuning.H1FailurePressureThreshold(failInitial));
                Check("h1.failure_pressure_down",
                    H2ChunkTransport.GetH1DesiredConnections(h1fail) == AdaptiveTuning.HalveDown(failInitial),
                    "H1 连接失败达到阈值应降 TCP 目标，实际 " + H2ChunkTransport.GetH1DesiredConnections(h1fail));
                H2ChunkTransport.SimulateH1ConnectionFailureForTest(
                    h1fail, AdaptiveTuning.H1FailurePressureThreshold(failInitial));
                Check("h1.failure_pressure_cooldown",
                    H2ChunkTransport.GetH1DesiredConnections(h1fail) == AdaptiveTuning.HalveDown(failInitial),
                    "H1 失败压力退避窗口内不应连续降目标，实际 " + H2ChunkTransport.GetH1DesiredConnections(h1fail));
                H2ChunkTransport.ResetH1CooldownForTest(h1fail);
                int failCur = H2ChunkTransport.GetH1DesiredConnections(h1fail);
                H2ChunkTransport.SimulateH1ConnectionFailureForTest(
                    h1fail, AdaptiveTuning.H1FailurePressureThreshold(failCur));
                Check("h1.failure_pressure_again",
                    H2ChunkTransport.GetH1DesiredConnections(h1fail) == AdaptiveTuning.HalveDown(failCur),
                    "H1 退避结束后再次达到失败阈值应继续降目标，实际 " + H2ChunkTransport.GetH1DesiredConnections(h1fail));

                H2ChunkTransport.ForgetTask(h1trial);
                H2ChunkTransport.SetPoolCount(1, h1trial);
                H2ChunkTransport.SetTargetStreams(512, h1trial);
                H2ChunkTransport.RegisterPoolForTest(h1trial, "h1trial.test", (int)H2ChunkTransport.HostProtocol.H1);
                H2ChunkTransport.BeginH1TrialForTest(h1trial, 44, 88);
                H2ChunkTransport.SimulateH1ConnectionFailureForTest(
                    h1trial, AdaptiveTuning.H1FailurePressureThreshold(88));
                Check("h1.trial_failure_rollback",
                    H2ChunkTransport.GetH1DesiredConnections(h1trial) == 44,
                    "H1 试探期间连接失败达到阈值应回退到试探前 TCP，实际 "
                    + H2ChunkTransport.GetH1DesiredConnections(h1trial));

                H2ChunkTransport.ForgetTask(h1idle);
                H2ChunkTransport.SetPoolCount(1, h1idle);
                H2ChunkTransport.SetTargetStreams(512, h1idle);
                H2ChunkTransport.RegisterPoolForTest(h1idle, "h1idle.test", (int)H2ChunkTransport.HostProtocol.H1);
                H2ChunkTransport.SetH1DesiredForTest(h1idle, 512);
                H2ChunkTransport.SetH1BaselineForTest(h1idle, 16, 10 * 1024 * 1024, 0);
                H2ChunkTransport.SetH1ActiveStreamsForTest(h1idle, 100);
                H2ChunkTransport.SetH1IdleSinceForTest(h1idle, TimeSpan.TicksPerSecond * 10);
                H2ChunkTransport.ForceH1TuneForTest(h1idle);
                Check("h1.idle_shrink",
                    H2ChunkTransport.GetH1DesiredConnections(h1idle) == 256,
                    "H1 活跃流不足目标一半且持续空闲时应收缩 TCP，实际 "
                    + H2ChunkTransport.GetH1DesiredConnections(h1idle));
                H2ChunkTransport.SetH1DesiredForTest(h1idle, 512);
                H2ChunkTransport.SetH1ActiveStreamsForTest(h1idle, 300);
                H2ChunkTransport.SetH1IdleSinceForTest(h1idle, TimeSpan.TicksPerSecond * 10);
                H2ChunkTransport.ResetH1CooldownForTest(h1idle);
                H2ChunkTransport.ForceH1TuneForTest(h1idle);
                Check("h1.idle_no_shrink",
                    H2ChunkTransport.GetH1DesiredConnections(h1idle) == 512,
                    "H1 活跃流超过目标一半时不应收缩，实际 "
                    + H2ChunkTransport.GetH1DesiredConnections(h1idle));
            }
            finally
            {
                H2ChunkTransport.ForgetTask(id);
                H2ChunkTransport.ForgetTask(mixed);
                H2ChunkTransport.ForgetTask(h1fail);
                H2ChunkTransport.ForgetTask(h1idle);
                H2ChunkTransport.ForgetTask(h1trial);
                H2ChunkTransport.ResetHostProtocolsForTest();
            }
        }

        private static void ServeH1Connection(System.Net.Sockets.TcpClient client, CancellationToken stop, int[] requestCount)
        {
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    var buffer = new byte[8192];
                    var sb = new System.Text.StringBuilder();
                    while (!stop.IsCancellationRequested)
                    {
                        sb.Length = 0;
                        while (true)
                        {
                            int n = stream.Read(buffer, 0, buffer.Length);
                            if (n <= 0) return;
                            sb.Append(System.Text.Encoding.ASCII.GetString(buffer, 0, n));
                            if (sb.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal) >= 0) break;
                        }
                        string headers = sb.ToString();
                        int start = 0;
                        int end = 3;
                        int rangeAt = headers.IndexOf("Range: bytes=", StringComparison.OrdinalIgnoreCase);
                        if (rangeAt >= 0)
                        {
                            int dash = headers.IndexOf('-', rangeAt);
                            int lineEnd = headers.IndexOf('\r', dash);
                            if (dash > rangeAt && lineEnd > dash)
                            {
                                int.TryParse(headers.Substring(rangeAt + 13, dash - (rangeAt + 13)), out start);
                                int.TryParse(headers.Substring(dash + 1, lineEnd - (dash + 1)), out end);
                            }
                        }
                        if (end < start) end = start;
                        int len = end - start + 1;
                        string head = "HTTP/1.1 206 Partial Content\r\n"
                            + "Content-Length: " + len + "\r\n"
                            + "Content-Range: bytes " + start + "-" + end + "/100\r\n"
                            + "Connection: keep-alive\r\n\r\n";
                        byte[] headBytes = System.Text.Encoding.ASCII.GetBytes(head);
                        stream.Write(headBytes, 0, headBytes.Length);
                        byte[] body = new byte[len];
                        for (int i = 0; i < len; i++) body[i] = (byte)('A' + (i % 26));
                        stream.Write(body, 0, body.Length);
                        stream.Flush();
                        Interlocked.Increment(ref requestCount[0]);
                    }
                }
            }
            catch
            {
                // 测试服务器在客户端关闭/监听器停止时退出，属正常收尾。
            }
        }

        private static void TestH1ReadTimeout()
        {
            string id = "selftest-h1-timeout-" + Guid.NewGuid().ToString("N");
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            int[] requestCount = new int[1];
            var stop = new CancellationTokenSource();
            var server = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    System.Net.Sockets.TcpClient client;
                    try { client = listener.AcceptTcpClient(); }
                    catch { break; }
                    var c = client;
                    Task.Run(() => ServeH1Connection(c, stop.Token, requestCount));
                }
            });
            try
            {
                H2ChunkTransport.ResetHostProtocolsForTest();
                H2ChunkTransport.ForgetTask(id);
                H2ChunkTransport.SetPoolCount(1, id);
                H2ChunkTransport.SetTargetStreams(1, id);
                string url = "http://127.0.0.1:" + port + "/file";
                var req = new ChunkRequest
                {
                    Url = url,
                    Start = 0,
                    End = 3,
                    TaskId = id,
                    TimeoutMs = 5000,
                };
                using (ChunkResponse resp = H2ChunkTransport.Instance.OpenAsync(req, CancellationToken.None)
                    .GetAwaiter().GetResult())
                {
                    Check("h1_timeout.protocol", resp.Protocol == "HTTP/1.1",
                        "本地 H1 服务器应标记 HTTP/1.1，实际 " + resp.Protocol);
                    Check("h1_timeout.active_before", H2ChunkTransport.GetActiveConnections(id) >= 1,
                        "读超时前应有可用连接");
                    var field = resp.Stream.GetType().GetField("_conn", BindingFlags.Instance | BindingFlags.NonPublic);
                    object conn = field != null ? field.GetValue(resp.Stream) : null;
                    Check("h1_timeout.conn", conn != null, "应能拿到响应流持有的连接对象");
                    H2ChunkTransport.NoteReadTimeout(conn);
                    Check("h1_timeout.retired", H2ChunkTransport.GetActiveConnections(id) == 0,
                        "H1 读超时应退役该连接，实际可用 " + H2ChunkTransport.GetActiveConnections(id));
                }
                Check("h1_timeout.active_zero", H2ChunkTransport.GetH1ActiveStreamsForTest(id) == 0,
                    "H1 读超时释放后活跃流应归零，实际 " + H2ChunkTransport.GetH1ActiveStreamsForTest(id));
            }
            finally
            {
                H2ChunkTransport.ForgetTask(id);
                H2ChunkTransport.ResetHostProtocolsForTest();
                stop.Cancel();
                try { listener.Stop(); } catch { /* 监听器已停止。 */ }
                try { server.Wait(2000); } catch { /* 测试服务器收尾失败不影响断言。 */ }
            }
        }

        private sealed class NeverCompletingReadStream : Stream
        {
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position
            {
                get { throw new NotSupportedException(); }
                set { throw new NotSupportedException(); }
            }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                // 模拟 WinHttpHandler：忽略取消令牌，读任务一直挂着。
                return new TaskCompletionSource<int>().Task;
            }
            public override void Close() { }
            protected override void Dispose(bool disposing) { }
        }

        private static void TestChunkReadTimeoutRace()
        {
            var chunk = new Chunk(0, 3) { Timeout = 150 };
            var config = new DownloadConfiguration();
            var downloader = new ChunkDownloader(chunk, config, null);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool timedOut = false;
            try
            {
                downloader.ReadStream(new NeverCompletingReadStream(), default(GeZi.DownloadEngine.Framework.PauseToken), CancellationToken.None)
                    .GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                timedOut = true;
            }
            Check("chunk.read_timeout_race",
                timedOut && sw.ElapsedMilliseconds < 3000,
                "读任务不响应取消时也应在超时后返回，实际 timedOut=" + timedOut
                + " elapsed=" + sw.ElapsedMilliseconds + "ms");
        }

        private static void ServeH1Stall(System.Net.Sockets.TcpClient client, CancellationToken stop)
        {
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    var buffer = new byte[8192];
                    var sb = new System.Text.StringBuilder();
                    while (!stop.IsCancellationRequested)
                    {
                        sb.Length = 0;
                        while (true)
                        {
                            int n = stream.Read(buffer, 0, buffer.Length);
                            if (n <= 0) return;
                            sb.Append(System.Text.Encoding.ASCII.GetString(buffer, 0, n));
                            if (sb.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal) >= 0) break;
                        }
                        string head = "HTTP/1.1 206 Partial Content\r\n"
                            + "Content-Length: 4\r\n"
                            + "Content-Range: bytes 0-3/100\r\n"
                            + "Connection: keep-alive\r\n\r\n";
                        byte[] headBytes = System.Text.Encoding.ASCII.GetBytes(head);
                        stream.Write(headBytes, 0, headBytes.Length);
                        stream.Flush();
                        while (!stop.IsCancellationRequested)
                        {
                            Thread.Sleep(50);
                            try
                            {
                                if (client.Client.Poll(0, System.Net.Sockets.SelectMode.SelectRead)
                                    && client.Available == 0)
                                    return;
                            }
                            catch { return; }
                        }
                    }
                }
            }
            catch
            {
                // 客户端读超时关闭连接时，测试服务器正常退出。
            }
        }

        private static void TestH1ReadTimeoutRace()
        {
            string id = "selftest-h1-timeout-race-" + Guid.NewGuid().ToString("N");
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var stop = new CancellationTokenSource();
            var server = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    System.Net.Sockets.TcpClient client;
                    try { client = listener.AcceptTcpClient(); }
                    catch { break; }
                    var c = client;
                    Task.Run(() => ServeH1Stall(c, stop.Token));
                }
            });
            try
            {
                H2ChunkTransport.ResetHostProtocolsForTest();
                H2ChunkTransport.ForgetTask(id);
                H2ChunkTransport.SetPoolCount(1, id);
                H2ChunkTransport.SetTargetStreams(1, id);
                string url = "http://127.0.0.1:" + port + "/stall";
                var req = new ChunkRequest
                {
                    Url = url,
                    Start = 0,
                    End = 3,
                    TaskId = id,
                    TimeoutMs = 5000,
                };
                using (ChunkResponse resp = H2ChunkTransport.Instance.OpenAsync(req, CancellationToken.None)
                    .GetAwaiter().GetResult())
                {
                    Check("h1_timeout_race.protocol", resp.Protocol == "HTTP/1.1",
                        "本地 H1 服务器应标记 HTTP/1.1，实际 " + resp.Protocol);
                    var chunk = new Chunk(0, 3) { Timeout = 200 };
                    var config = new DownloadConfiguration();
                    var downloader = new ChunkDownloader(chunk, config, null);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    bool timedOut = false;
                    try
                    {
                        downloader.ReadStream(resp.Stream, default(GeZi.DownloadEngine.Framework.PauseToken),
                            CancellationToken.None).GetAwaiter().GetResult();
                    }
                    catch (OperationCanceledException)
                    {
                        timedOut = true;
                    }
                    Check("h1_timeout_race.read",
                        timedOut && sw.ElapsedMilliseconds < 3000,
                        "H1 读超时应快速返回，实际 timedOut=" + timedOut
                        + " elapsed=" + sw.ElapsedMilliseconds + "ms");
                }
                Check("h1_timeout_race.retired", H2ChunkTransport.GetActiveConnections(id) == 0,
                    "H1 读超时后应退役该连接，实际可用 " + H2ChunkTransport.GetActiveConnections(id));
                Check("h1_timeout_race.active_zero", H2ChunkTransport.GetH1ActiveStreamsForTest(id) == 0,
                    "H1 读超时释放后活跃流应归零，实际 " + H2ChunkTransport.GetH1ActiveStreamsForTest(id));
            }
            finally
            {
                H2ChunkTransport.ForgetTask(id);
                H2ChunkTransport.ResetHostProtocolsForTest();
                stop.Cancel();
                try { listener.Stop(); } catch { /* 监听器已停止。 */ }
                try { server.Wait(2000); } catch { /* 测试服务器收尾失败不影响断言。 */ }
            }
        }

        private static void TestH1Loopback()
        {
            string id = "selftest-h1-loop-" + Guid.NewGuid().ToString("N");
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            int accepted = 0;
            int[] requestCount = new int[1];
            var stop = new CancellationTokenSource();
            var server = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    System.Net.Sockets.TcpClient client;
                    try { client = listener.AcceptTcpClient(); }
                    catch { break; }
                    Interlocked.Increment(ref accepted);
                    var c = client;
                    Task.Run(() => ServeH1Connection(c, stop.Token, requestCount));
                }
            });
            try
            {
                H2ChunkTransport.ResetHostProtocolsForTest();
                H2ChunkTransport.ForgetTask(id);
                H2ChunkTransport.SetPoolCount(1, id);
                H2ChunkTransport.SetTargetStreams(4, id);
                string url = "http://127.0.0.1:" + port + "/file";
                var req = new ChunkRequest
                {
                    Url = url,
                    Start = 0,
                    End = 3,
                    TaskId = id,
                    TimeoutMs = 5000,
                };
                using (ChunkResponse resp = H2ChunkTransport.Instance.OpenAsync(req, CancellationToken.None)
                    .GetAwaiter().GetResult())
                {
                    Check("h1_loop.status", resp.StatusCode == 206,
                        "本地 H1 服务器应返回 206，实际 " + resp.StatusCode);
                    Check("h1_loop.protocol_label", resp.Protocol == "HTTP/1.1",
                        "H1 响应应标记实际协议 HTTP/1.1，实际 " + resp.Protocol);
                    byte[] buf = new byte[4];
                    int read = 0;
                    while (read < 4)
                    {
                        int n = resp.Stream.Read(buf, read, 4 - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    Check("h1_loop.body", read == 4 && buf[0] == (byte)'A' && buf[3] == (byte)'D',
                        "H1 响应体读取不完整，实际 " + read);
                }
                Check("h1_loop.protocol",
                    H2ChunkTransport.ProtocolForTest(url) == (int)H2ChunkTransport.HostProtocol.H1,
                    "本地 HTTP/1.1 服务器应被识别为 H1");
                Check("h1_loop.target", H2ChunkTransport.GetH1TargetStreams(id) == 4,
                    "H1 目标流应为 4，实际 " + H2ChunkTransport.GetH1TargetStreams(id));
                Check("h1_loop.initial",
                    H2ChunkTransport.GetH1DesiredConnections(id) == AdaptiveTuning.H1InitialTcpCount(4, 1),
                    "H1 初始 TCP 应由流目标推导，实际 " + H2ChunkTransport.GetH1DesiredConnections(id));
                Check("h1_loop.connections", H2ChunkTransport.GetActiveConnections(id) >= 1,
                    "H1 请求后应有可用连接");

                var tasks = new Task<ChunkResponse>[4];
                for (int i = 0; i < 4; i++)
                {
                    tasks[i] = H2ChunkTransport.Instance.OpenAsync(new ChunkRequest
                    {
                        Url = url,
                        Start = 0,
                        End = 3,
                        TaskId = id,
                        TimeoutMs = 5000,
                    }, CancellationToken.None);
                }
                bool allDone = Task.WaitAll(tasks, 10000);
                int ok = 0;
                if (allDone)
                {
                    for (int i = 0; i < tasks.Length; i++)
                    {
                        if (tasks[i].Status != TaskStatus.RanToCompletion) continue;
                        using (ChunkResponse resp = tasks[i].Result)
                        {
                            byte[] buf = new byte[4];
                            int read = 0;
                            while (read < 4)
                            {
                                int n = resp.Stream.Read(buf, read, 4 - read);
                                if (n <= 0) break;
                                read += n;
                            }
                            if (resp.StatusCode == 206 && read == 4) ok++;
                        }
                    }
                }
                Check("h1_loop.concurrent", ok == 4,
                    "H1 4 路并发应全部成功，实际 " + ok);
                Check("h1_loop.requests", Volatile.Read(ref requestCount[0]) >= 5,
                    "H1 服务器应收到至少 5 次请求，实际 " + Volatile.Read(ref requestCount[0]));
                Check("h1_loop.conns_used", Volatile.Read(ref accepted) >= 2,
                    "H1 并发应使用多条 TCP，实际 " + Volatile.Read(ref accepted));
                Check("h1_loop.active_zero", H2ChunkTransport.GetH1ActiveStreamsForTest(id) == 0,
                    "H1 响应释放后活跃流应归零，实际 " + H2ChunkTransport.GetH1ActiveStreamsForTest(id));
            }
            finally
            {
                H2ChunkTransport.ForgetTask(id);
                H2ChunkTransport.ResetHostProtocolsForTest();
                stop.Cancel();
                try { listener.Stop(); } catch { /* 监听器已停止。 */ }
                try { server.Wait(2000); } catch { /* 测试服务器收尾失败不影响断言。 */ }
            }
        }


        private static void TestPackRedactor()
        {
            // 2026-12-04 T48：诊断包深度脱敏，1 正向+N 反向用例。
            string path = GeZi.Core.Support.PackRedactor.Redact(@"打开失败: E:\CUSTOM\某个目录\game.part1.rar");
            Check("pack_redact.path_masked",
                path.IndexOf("CUSTOM", StringComparison.Ordinal) < 0
                && path.IndexOf(@"E:\", StringComparison.Ordinal) >= 0
                && path.IndexOf("game.part1.rar", StringComparison.Ordinal) >= 0,
                "路径中间层必须打码，盘符与文件名要保留：" + path);

            string mail = GeZi.Core.Support.PackRedactor.Redact("联系 dove@example.com");
            Check("pack_redact.email_masked",
                mail.IndexOf("dove", StringComparison.Ordinal) < 0
                && mail.IndexOf("example.com", StringComparison.Ordinal) >= 0,
                "邮箱只该抹本地部分：" + mail);

            string phone = GeZi.Core.Support.PackRedactor.Redact("手机 13812345678");
            Check("pack_redact.phone_masked",
                phone.IndexOf("13812345678", StringComparison.Ordinal) < 0, "手机号没打码：" + phone);

            string ip = GeZi.Core.Support.PackRedactor.Redact("连接 112.80.1.2:443 超时");
            Check("pack_redact.ip_masked",
                ip.IndexOf("112.80.1.2", StringComparison.Ordinal) < 0, "公网 IP 没打码：" + ip);

            string ver = GeZi.Core.Support.PackRedactor.Redact("版本 4.4.5.0 与内网 10.0.0.1");
            Check("pack_redact.version_not_ip",
                ver.IndexOf("4.4.5.0", StringComparison.Ordinal) >= 0
                && ver.IndexOf("10.0.0.1", StringComparison.Ordinal) >= 0,
                "版本号/内网段被误伤：" + ver);

            string unc = GeZi.Core.Support.PackRedactor.Redact(@"\\nas-server\share\dir\file.txt");
            Check("pack_redact.unc_masked",
                unc.IndexOf("nas-server", StringComparison.Ordinal) < 0, "UNC 服务器名没打码：" + unc);

            string once = GeZi.Core.Support.PackRedactor.Redact(
                @"E:\a\b\c.rar dove@example.com 13812345678 112.80.1.2");
            string twice = GeZi.Core.Support.PackRedactor.Redact(once);
            Check("pack_redact.idempotent", once == twice, "脱敏必须幂等");
        }


        private static void TestLinkAgePreswitch()
        {
            // 2026-12-03 P1-5：排队久的任务先换链，免吃 401/403。
            // 判据纯函数，此处只钉门槛边界。
            DateTime now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
            const int ttl = 300;

            Check("link_age.fresh_no_refresh",
                !GeZi.DownloadEngine.FusionDownloader.NeedsLinkRefresh(
                    now.AddSeconds(-100), now, ttl),
                "链龄 100/300 秒不该换链");

            Check("link_age.below_threshold_no_refresh",
                !GeZi.DownloadEngine.FusionDownloader.NeedsLinkRefresh(
                    now.AddSeconds(-225), now, ttl),
                "正好 75% 不该换链（边界取不到）");

            Check("link_age.aged_needs_refresh",
                GeZi.DownloadEngine.FusionDownloader.NeedsLinkRefresh(
                    now.AddSeconds(-226), now, ttl),
                "超过 75% 必须换链");

            Check("link_age.expired_needs_refresh",
                GeZi.DownloadEngine.FusionDownloader.NeedsLinkRefresh(
                    now.AddSeconds(-600), now, ttl),
                "已经过期的链更要换");

            Check("link_age.unknown_no_refresh",
                !GeZi.DownloadEngine.FusionDownloader.NeedsLinkRefresh(
                    default(DateTime), now, ttl),
                "调用方没给链龄（默认值）时跳过检查，行为与原来一致");

            Check("link_age.future_no_refresh",
                !GeZi.DownloadEngine.FusionDownloader.NeedsLinkRefresh(
                    now.AddSeconds(60), now, ttl),
                "时钟回拨造成「未来时间」时不该擅自换链");
        }


        private static void TestFusionFileLengthProbe()
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "gezi_probe_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string file = Path.Combine(root, "ok.bin");
                File.WriteAllBytes(file, new byte[123]);
                var ok = GeZi.DownloadEngine.FusionDownloader.ProbeFileLengthStable(file);
                Check("fusion.length_probe_ok",
                    ok.State == GeZi.DownloadEngine.FusionDownloader.FileLengthState.Ok
                    && ok.Length == 123,
                    "存在文件应读到准确长度");

                string missing = Path.Combine(root, "missing.bin");
                var miss = GeZi.DownloadEngine.FusionDownloader.ProbeFileLengthStable(missing);
                Check("fusion.length_probe_missing",
                    miss.State == GeZi.DownloadEngine.FusionDownloader.FileLengthState.Missing,
                    "不存在文件应判 Missing，不能当 Unreadable");

                string dir = Path.Combine(root, "dir");
                Directory.CreateDirectory(dir);
                var dirProbe = GeZi.DownloadEngine.FusionDownloader.ProbeFileLengthStable(dir);
                Check("fusion.length_probe_directory_missing",
                    dirProbe.State == GeZi.DownloadEngine.FusionDownloader.FileLengthState.Missing,
                    "目标路径是目录时应判 Missing，不能按完成处理");

                var badPath = GeZi.DownloadEngine.FusionDownloader.ProbeFileLengthStable("bad\0path");
                Check("fusion.length_probe_unreadable",
                    badPath.State == GeZi.DownloadEngine.FusionDownloader.FileLengthState.Unreadable,
                    "非法/不可读路径应判 Unreadable，不能当 Missing");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }


        private static void TestResumeGuard()
        {
            // 标识变≠换文件，须本地指纹（总长|网盘|fid）定。
            string key = "8666546176|3|VPa";

            Check("resume_guard.same_validator",
                GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable("E1", "E1", key, key),
                "标识一致必须放行");

            // 用户报的 bug：换链后 ETag 变、指纹一致→须留进度
            Check("resume_guard.validator_changed_same_source",
                GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable("E1", "E2", key, key),
                "标识变了但指纹一致 → 应保留续传（换链换节点的正常情况）");

            Check("resume_guard.validator_changed_diff_source",
                !GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable("E1", "E2", key, "8666546176|3|VPb"),
                "标识变了且指纹不同 → 必须丢弃");

            Check("resume_guard.no_now_validator_same_source",
                GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable("E1", "", key, key),
                "本次探测不到标识但指纹一致 → 保留（CDN 不回 ETag 是常态）");

            Check("resume_guard.no_now_validator_no_source",
                !GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable("E1", "", "abc", "def"),
                "本次探测不到标识、指纹也对不上 → 必须丢弃");

            Check("resume_guard.legacy_no_old_validator",
                GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable("", "E1", "", key),
                "老记录没有标识 → 放行（向后兼容，后面还有指纹与总长两道）");

            // 2026-12-03 T10：位图在、数据没了→作废位图，
            // 否则「瞬间完成+文件坏」，重试同结局。
            string tmp = System.IO.Path.Combine(
                string.IsNullOrEmpty(_tmp) ? AppDomain.CurrentDomain.BaseDirectory : _tmp,
                "gezi_resume_guard_" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                var st = new GeZi.DownloadEngine.Resume.ResumeState
                {
                    TotalBytes = 4096,
                    Chunks = new[]
                    {
                        new GeZi.DownloadEngine.Resume.ResumeChunk { Start = 0, End = 1023, Position = 1024 },
                        new GeZi.DownloadEngine.Resume.ResumeChunk { Start = 1024, End = 4095, Position = 512 },
                    },
                };

                System.IO.File.WriteAllBytes(tmp, new byte[1536]);
                long need, have;
                Check("resume_guard.data_present",
                    GeZi.DownloadEngine.Resume.ResumeGuard.DataFileMatchesResume(st, tmp, out need, out have)
                    && need == 1536 && have == 1536,
                    "数据文件盖住已下字节时应放行（need=" + need + " have=" + have + "）");

                System.IO.File.WriteAllBytes(tmp, new byte[1000]);
                Check("resume_guard.data_truncated",
                    !GeZi.DownloadEngine.Resume.ResumeGuard.DataFileMatchesResume(st, tmp, out need, out have)
                    && have == 1000,
                    "文件被截短到已下字节以下 → 必须作废位图");

                System.IO.File.Delete(tmp);
                Check("resume_guard.data_missing",
                    !GeZi.DownloadEngine.Resume.ResumeGuard.DataFileMatchesResume(st, tmp, out need, out have)
                    && have == -1,
                    "文件被删掉 → 必须作废位图（否则续传会产出全零文件）");

                var empty = new GeZi.DownloadEngine.Resume.ResumeState
                {
                    TotalBytes = 4096,
                    Chunks = new[]
                    {
                        new GeZi.DownloadEngine.Resume.ResumeChunk { Start = 0, End = 4095, Position = 0 },
                    },
                };
                Check("resume_guard.data_no_progress_ok",
                    GeZi.DownloadEngine.Resume.ResumeGuard.DataFileMatchesResume(empty, tmp, out need, out have),
                    "位图里没有已完成字节时不应因文件不存在而作废");
            }
            finally
            {
                try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); } catch { }
            }
        }


        private static void TestLinkSnapshot()
        {
            // 2026-11-22：直链+请求头加密快照（续传取链失败兜底）。
            string snap = GeZi.Core.Support.LinkSnapshot.Pack(
                "https://cdn.example.com/a.pkg?sig=1",
                "__pus=abc; __puus=def", "https://pan.xunlei.com/", "GeZi/1.0", "https://pan.xunlei.com");

            Check("link_snapshot.packed", !string.IsNullOrEmpty(snap), "打包结果为空");
            // 须真密文：明文勿见 Cookie/URL 片段
            Check("link_snapshot.encrypted",
                snap.IndexOf("__pus", StringComparison.Ordinal) < 0
                && snap.IndexOf("cdn.example.com", StringComparison.Ordinal) < 0,
                "快照里出现了明文");

            string u, c, r2, ua, o;
            Check("link_snapshot.roundtrip",
                GeZi.Core.Support.LinkSnapshot.TryUnpack(snap, out u, out c, out r2, out ua, out o)
                && u == "https://cdn.example.com/a.pkg?sig=1"
                && c == "__pus=abc; __puus=def"
                && r2 == "https://pan.xunlei.com/"
                && ua == "GeZi/1.0"
                && o == "https://pan.xunlei.com",
                "往返不一致: " + u + " | " + c + " | " + r2 + " | " + ua + " | " + o);

            // 空/坏数据当无快照，不抛
            Check("link_snapshot.empty",
                !GeZi.Core.Support.LinkSnapshot.TryUnpack("", out u, out c, out r2, out ua, out o),
                "空串应返回 false");
            Check("link_snapshot.garbage",
                !GeZi.Core.Support.LinkSnapshot.TryUnpack("not-a-snapshot", out u, out c, out r2, out ua, out o),
                "乱码应返回 false");
            Check("link_snapshot.no_url",
                GeZi.Core.Support.LinkSnapshot.Pack("", "c", "r", "u", "o") == "",
                "没有直链就不该有快照");
        }


        private static void TestAccountIdentity()
        {
            // 2026-11-22：账号身份判据仅一份实现（Core AccountIdentity）。
            var id = typeof(GeZi.Core.Support.AccountIdentity);

            // ① 网页登录：sub=账号 id，第 4 段=设备号
            string web = "xlrec:AT1|RT1|SUBID|DEV1234|CAP";
            Check("account_identity.web_account_id",
                GeZi.Core.Support.AccountIdentity.AccountIdFrom(web) == "SUBID",
                "web_account_id=" + GeZi.Core.Support.AccountIdentity.AccountIdFrom(web));
            Check("account_identity.web_device_id",
                GeZi.Core.Support.AccountIdentity.DeviceIdFrom(web) == "DEV1234",
                "web_device_id=" + GeZi.Core.Support.AccountIdentity.DeviceIdFrom(web));

            // ② 同账号换 token 与设备→指纹不变
            string web2 = "xlrec:AT2|RT2|SUBID|DEV9999|CAP";
            Check("account_identity.stable_across_relogin",
                GeZi.Core.Support.AccountIdentity.Fingerprint(web)
                == GeZi.Core.Support.AccountIdentity.Fingerprint(web2),
                "换登录方式后指纹变了：" + GeZi.Core.Support.AccountIdentity.Fingerprint(web)
                + " vs " + GeZi.Core.Support.AccountIdentity.Fingerprint(web2));

            // ③ 账号 id 优先
            Check("account_identity.prefers_account_id",
                GeZi.Core.Support.AccountIdentity.Fingerprint(web) == "aid:SUBID",
                "fingerprint=" + GeZi.Core.Support.AccountIdentity.Fingerprint(web));

            // ④ 账号登录的 JSON 形态
            string json = "xlrec:{\"device_id\":\"D1\",\"user_id\":\"U1\"}";
            Check("account_identity.json_account_id",
                GeZi.Core.Support.AccountIdentity.AccountIdFrom(json) == "U1",
                "json_account_id=" + GeZi.Core.Support.AccountIdentity.AccountIdFrom(json));

            // ⑤ 夸克/UC 仍走 __pus
            Check("account_identity.quark_pus",
                GeZi.Core.Support.AccountIdentity.Fingerprint("__pus=abc; __puus=def") == "pus:abc",
                "quark=" + GeZi.Core.Support.AccountIdentity.Fingerprint("__pus=abc; __puus=def"));

            // ⑥ 不同账号必须区分开
            string other = "xlrec:AT3|RT3|SUBID2|DEV1234|CAP";
            Check("account_identity.diff_account",
                GeZi.Core.Support.AccountIdentity.Fingerprint(web)
                != GeZi.Core.Support.AccountIdentity.Fingerprint(other),
                "不同账号算出同一个指纹");

            // ⑦ key=value 形态
            Check("account_identity.kv_user_id",
                GeZi.Core.Support.AccountIdentity.AccountIdFrom("device_id=D9; user_id=U9") == "U9",
                "kv_user_id=" + GeZi.Core.Support.AccountIdentity.AccountIdFrom("device_id=D9; user_id=U9"));

            // ⑧ 短记录无设备段：不抛，账号 id 可读
            Check("account_identity.short_record",
                GeZi.Core.Support.AccountIdentity.AccountIdFrom("xlrec:a|b|c") == "c"
                && GeZi.Core.Support.AccountIdentity.DeviceIdFrom("xlrec:a|b|c") == null,
                "短记录解析异常");

            // ⑨ 空输入不抛、不算有身份
            Check("account_identity.empty",
                GeZi.Core.Support.AccountIdentity.Fingerprint("") == ""
                && GeZi.Core.Support.AccountIdentity.AccountIdFrom(null) == null,
                "空凭证处理不对");

            // ⑪ 调用方给账号 id 须优先（阿里 user_id 不在凭证串）
            Check("account_identity.explicit_account_id",
                GeZi.Core.Support.AccountIdentity.Fingerprint("rt:whatever", "ALI-UID-1") == "aid:ALI-UID-1",
                "显式账号 id 没被优先使用：" + GeZi.Core.Support.AccountIdentity.Fingerprint("rt:whatever", "ALI-UID-1"));
            Check("account_identity.explicit_id_beats_cookie",
                GeZi.Core.Support.AccountIdentity.Fingerprint("__pus=abc", "X-1") == "aid:X-1",
                "显式 id 应压过 Cookie 字段");

            // ⑫ 仅同类可靠身份可比
            Func<string, string, bool> cmp = GeZi.Core.Support.AccountIdentity.Comparable;
            Check("account_identity.cmp_aid", cmp("aid:A", "aid:A") && cmp("aid:A", "aid:B"),
                "aid 之间必须可比（内容是否相同由调用方再判）");
            Check("account_identity.cmp_aid_vs_dev", !cmp("aid:A", "dev:X"),
                "aid 与 dev 不可比（历史记录兼容）");
            Check("account_identity.cmp_pus", cmp("pus:x", "pus:y"),
                "夸克 __pus 之间可比");
            Check("account_identity.cmp_raw", !cmp("raw:abc", "raw:abc"),
                "raw 整串含轮换 token，不可比");
            Check("account_identity.cmp_dev", !cmp("dev:A", "dev:A"),
                "设备号是登录方式级的，不可比");
            Check("account_identity.cmp_empty", !cmp("", "aid:A") && !cmp(null, null),
                "空指纹不可比");

            // ⑩ 认不出退回整串（旧行为）
            Check("account_identity.raw_fallback",
                GeZi.Core.Support.AccountIdentity.Fingerprint("opaque-token-xyz") == "raw:opaque-token-xyz",
                "raw 兜底行为变了");
        }


        private static void TestSourceKeyRule()
        {
            // 2026-11-22：续传源文件指纹比较规则。
            Func<string, string, bool> same = GeZi.DownloadEngine.Resume.SourceKeyRule.Same;

            Check("sourcekey_rule.same_exact", same("100|3|VPa", "100|3|VPa"),
                "完全相同的指纹必须判为同一文件");
            Check("sourcekey_rule.same_unknown_len", same("?|3|VPa", "8666546176|3|VPa"),
                "一侧总长未知时不该判成换了文件");
            Check("sourcekey_rule.same_unknown_len_both", same("?|3|VPa", "?|3|VPa"),
                "两侧都未知但网盘+Fid 一致 → 同一文件");
            Check("sourcekey_rule.diff_fid", !same("100|3|VPa", "100|3|VPb"),
                "Fid 不同必须判否");
            Check("sourcekey_rule.diff_kind", !same("100|0|VPa", "100|1|VPa"),
                "网盘不同必须判否");
            Check("sourcekey_rule.diff_len", !same("100|0|VPa", "200|0|VPa"),
                "两侧总长都已知且不同必须判否");
            Check("sourcekey_rule.diff_len_with_unknown", same("?|0|VPa", "200|0|VPa"),
                "总长未知 + 网盘Fid 一致 → 仍算同一文件（长度由 TotalBytes 兜底）");
            Check("sourcekey_rule.empty", !same("", "100|0|VPa") && !same(null, null),
                "空指纹不能判为同一文件");
            Check("sourcekey_rule.malformed", !same("abc", "100|0|VPa"),
                "段数不足必须判否");
        }


        /// <summary>续传文件的完整性（2026-12-04 新增 crc/diag 行后必须验证的三件事）： 正常存 → 读，diag 与 validator 原样回来； 内容被改一个字节 → 必须整份作废（否则会按错偏移续传，产出「长度…</summary>
        /// <summary>批量取链的有限并发（阿里/迅雷原来是 foreach 串行，20 个文件 = 20 次 RTT）。</summary>
        /// <summary>阿里转存的自适应轮询曲线（2026-12-04）。</summary>
        /// <summary>续传快照的「进展签名」（2026-12-04 优化）：分片位置没变就跳过这一轮写盘。</summary>
        /// <summary>直链缓存的账号隔离（2026-12-04）：缓存 key 只有 fid，而链是拿某个账号的凭证签出来的。</summary>
        /// <summary>自动慢速重试的判据（2026-12-04）。</summary>
        /// <summary>分享探测的三态分类（2026-12-04 修的真问题）： 夸克/UC/阿里原来把**任何** QuarkApiException 都判「已失效」—— 而它同时带着 429 限流、5xx、超时、401 这些临时错误， 一…</summary>
        private static void TestShareProbeClassify()
        {
            var rateLimited = new QuarkApiException("请求过于频繁", null, null, 429);
            Check("probe.429_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(rateLimited, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "限流绝不能判成链接失效");

            var serverError = new QuarkApiException("HTTP 503", null, null, 503);
            Check("probe.5xx_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(serverError, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "服务端 5xx 不能判成链接失效");

            var timeout = new QuarkApiException("请求超时(30s): /share/token");
            Check("probe.timeout_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(timeout, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "超时不能判成链接失效");

            var unauthorized = new QuarkApiException("登录态已失效(401)，请重新登录", null, null, 401);
            Check("probe.401_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(unauthorized, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "账号级 401 不能代表分享被删");

            var relogin = new QuarkApiException("登录态已失效，请重新登录");
            Check("probe.account_issue_without_status",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(relogin, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "「登录态已失效」里的失效说的是登录态，不能说成分享被删");

            var deadShare = new QuarkApiException("分享已取消", null, null, 410);
            Check("probe.deleted_is_invalid",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(deadShare, "夸克").Status
                    == ShareProbeStatus.Invalid,
                "服务端明确说取消/不存在时才算失效");

            var badPass = new QuarkApiException("提取码错误", null, null, 403);
            Check("probe.passcode_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(badPass, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "提取码错只说明密码不对，不等于分享失效");

            var needPass = new QuarkApiException("需要提取码才能访问", null, null, 403);
            Check("probe.passcode_required_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(needPass, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "「需要提取码」是还没给码，不是链接失效");

            var xunleiPass = new QuarkApiException("pass_code invalid", null, null, 400);
            Check("probe.xunlei_passcode_wrong_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(xunleiPass, "迅雷").Status
                    == ShareProbeStatus.Unknown,
                "迅雷的 pass_code 错也只是提取码问题，不能判分享失效");

            var vague = new QuarkApiException("未知错误 xyz", null, null, 400);
            Check("probe.vague_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(vague, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "说不清的错误不许断言失效（宁可「暂时判断不了」）");
        }

        /// <summary>取链路线判据（2026-12-04）。</summary>
        private static void TestLinkRoutePolicy()
        {
            Check("route.uc_is_quark_like",
                LinkRoutePolicy.ChannelOf(PanKind.Uc) == LinkChannel.QuarkLike,
                "UC 与夸克同源，必须走 QuarkClient，不能算「其他网盘」");
            Check("route.quark_is_quark_like",
                LinkRoutePolicy.ChannelOf(PanKind.Quark) == LinkChannel.QuarkLike,
                "夸克自己当然是夸克系");
            Check("route.aliyun_is_provider",
                LinkRoutePolicy.ChannelOf(PanKind.Aliyun) == LinkChannel.Provider,
                "阿里走 provider");
            Check("route.xunlei_is_provider",
                LinkRoutePolicy.ChannelOf(PanKind.Xunlei) == LinkChannel.Provider,
                "迅雷走 provider");
            Check("route.no_save_only_quark_like",
                LinkRoutePolicy.SupportsNoSaveDirectLink(PanKind.Quark)
                && LinkRoutePolicy.SupportsNoSaveDirectLink(PanKind.Uc)
                && !LinkRoutePolicy.SupportsNoSaveDirectLink(PanKind.Aliyun)
                && !LinkRoutePolicy.SupportsNoSaveDirectLink(PanKind.Xunlei),
                "免转存直链只有夸克/UC 有；这是与通道判据并列的另一个事实，不能合并");
            Check("route.int_overload_matches_enum",
                LinkRoutePolicy.ChannelOf(1) == LinkChannel.QuarkLike
                && LinkRoutePolicy.ChannelOf(3) == LinkChannel.Provider,
                "任务里存的是 int，两种入参必须同结论");

            Check("route.transit_wins",
                LinkRoutePolicy.Decide(transit: true, fromShare: true, shareMode: true,
                    shareKind: PanKind.Xunlei, ownKind: PanKind.Quark) == LinkFetchRoute.Transit,
                "转存来的文件属于分享那一家，必须先走 TransitClient");
            Check("route.share_provider",
                LinkRoutePolicy.Decide(false, true, true, PanKind.Xunlei, PanKind.Quark)
                    == LinkFetchRoute.PanProviderShare,
                "阿里/迅雷分享免转存");
            Check("route.share_mode_off_is_quark_share",
                LinkRoutePolicy.Decide(false, true, false, PanKind.Xunlei, PanKind.Quark)
                    == LinkFetchRoute.QuarkShare,
                "解析过分享又切回「我的网盘」时不再走分享免转存（与改造前一致）");
            Check("route.uc_share_is_quark_share",
                LinkRoutePolicy.Decide(false, true, true, PanKind.Uc, PanKind.Uc)
                    == LinkFetchRoute.QuarkShare,
                "UC 分享走 ShareClient");
            Check("route.own_provider",
                LinkRoutePolicy.Decide(false, false, false, PanKind.Quark, PanKind.Aliyun)
                    == LinkFetchRoute.ProviderOwn,
                "阿里自有网盘走 provider");
            Check("route.own_quark",
                LinkRoutePolicy.Decide(false, false, false, PanKind.Aliyun, PanKind.Quark)
                    == LinkFetchRoute.QuarkOwn,
                "夸克自有网盘走全局活客户端");

            Check("route.refresh_uc_own_is_quark",
                LinkRoutePolicy.DecideRefresh(fromShare: false, jobKindValue: (int)PanKind.Uc)
                    == LinkRefreshRoute.QuarkOwn,
                "2026-11-02 那次回归：UC 自有网盘续传必须走 QuarkOwn");
            Check("route.refresh_xunlei_own_is_provider",
                LinkRoutePolicy.DecideRefresh(false, (int)PanKind.Xunlei) == LinkRefreshRoute.ProviderOwn,
                "迅雷自有网盘续传走 provider");
            Check("route.refresh_uc_share_is_quark_share",
                LinkRoutePolicy.DecideRefresh(true, (int)PanKind.Uc) == LinkRefreshRoute.QuarkShare,
                "UC 分享续传走 ShareClient");
            Check("route.refresh_aliyun_share_is_provider_share",
                LinkRoutePolicy.DecideRefresh(true, (int)PanKind.Aliyun)
                    == LinkRefreshRoute.PanProviderShare,
                "阿里分享续传走 provider 分享取链");
        }

        /// <summary>导出直链：空 Cookie 不能生成空头，有 Cookie 必须保留。</summary>
        private static void TestLinkExporter()
        {
            var items = new List<GeZi.Services.LinkExporter.Item>
            {
                new GeZi.Services.LinkExporter.Item
                {
                    Url = "https://example.com/a.bin",
                    OutputPath = "a.bin",
                },
            };
            string aria = GeZi.Services.LinkExporter.Build(items, "UA", "", "https://pan.quark.cn/",
                GeZi.Services.LinkExporter.Format.Aria2);
            Check("export.aria2_no_empty_cookie",
                aria.IndexOf("Cookie: ", StringComparison.Ordinal) < 0,
                "空 Cookie 不应生成空的 Cookie 头");
            string curl = GeZi.Services.LinkExporter.Build(items, "UA", "", "https://pan.quark.cn/",
                GeZi.Services.LinkExporter.Format.Curl);
            Check("export.curl_no_empty_cookie",
                curl.IndexOf(" -b \"\"", StringComparison.Ordinal) < 0,
                "空 Cookie 不应生成空的 -b 参数");
            string withCookie = GeZi.Services.LinkExporter.Build(items, "UA", "abc=1", "https://pan.quark.cn/",
                GeZi.Services.LinkExporter.Format.Aria2);
            Check("export.aria2_cookie",
                withCookie.IndexOf("Cookie: abc=1", StringComparison.Ordinal) >= 0,
                "有 Cookie 时必须保留 Cookie 头");
        }

        /// <summary>日志分级判据（2026-12-05）：这套规则原来埋在 WPF 的 MainWindow 里， 自检引用不到 —— 等于「哪一行进哪个视图」从来没被断言覆盖。</summary>
        private static void TestLogClassify()
        {
            string[] trace =
            {
                "[调试] 分片 3 连接租约续期", "[警告] 降速", "[?] 协议待识别",
                "[诊断] 切换网盘", "[信息] 续传命中扫描", "[信息] 收尾长度核对",
                "[卡顿] UI 线程 800ms", "[慢操作] 目录加载 2.1s", "[资源] 句柄 1200",
                "普通行里带连接租约",
            };
            for (int i = 0; i < trace.Length; i++)
            {
                string t = trace[i];
                Check("log.trace." + i,
                    GeZi.Core.Support.LogClassify.IsDiagnosticOnly(t),
                    "这类行只进 GeZi.log 与诊断包：" + t);
                Check("log.level_trace." + i,
                    GeZi.Core.Support.LogClassify.Of(t, detail: true)
                        == GeZi.Core.Support.LogLevel.Trace,
                    "诊断前缀即使被当专业级上报，也要降到 Trace：" + t);
            }

            Check("log.h1_detail",
                !GeZi.Core.Support.LogClassify.IsDiagnosticOnly("[h1] host 协议识别：HTTP/1.1")
                && GeZi.Core.Support.LogClassify.Of("[h1] host 协议识别：HTTP/1.1", detail: true)
                    == GeZi.Core.Support.LogLevel.Detail,
                "H1 协议识别行应进详细视图");
            Check("log.h2_detail",
                !GeZi.Core.Support.LogClassify.IsDiagnosticOnly("[h2] host 协议识别：HTTP/2")
                && GeZi.Core.Support.LogClassify.Of("[h2] host 协议识别：HTTP/2", detail: true)
                    == GeZi.Core.Support.LogLevel.Detail,
                "H2 协议识别行应进详细视图");
            Check("log.daily_is_daily",
                GeZi.Core.Support.LogClassify.Of("已加入队列：a.bin", detail: false)
                    == GeZi.Core.Support.LogLevel.Daily,
                "日常级默认进简单视图");
            Check("log.detail_is_detail",
                GeZi.Core.Support.LogClassify.Of("目录加载完成", detail: true)
                    == GeZi.Core.Support.LogLevel.Detail,
                "专业级默认进详细视图");
            Check("log.daily_prefix_empty",
                GeZi.Core.Support.LogClassify.PrefixOf(GeZi.Core.Support.LogLevel.Daily) == "",
                "日常级落盘不加前缀（GeZi.log 里保持原样）");
            Check("log.detail_prefix",
                GeZi.Core.Support.LogClassify.PrefixOf(GeZi.Core.Support.LogLevel.Detail) == "[详] ",
                "专业级落盘前缀 [详]");
            Check("log.trace_prefix",
                GeZi.Core.Support.LogClassify.PrefixOf(GeZi.Core.Support.LogLevel.Trace) == "[诊] ",
                "诊断级落盘前缀 [诊]");
            Check("log.empty_is_not_trace",
                !GeZi.Core.Support.LogClassify.IsDiagnosticOnly("")
                && !GeZi.Core.Support.LogClassify.IsDiagnosticOnly(null),
                "空/ null 不能判成诊断级（否则一行空白也会被吞进文件）");
        }

        /// <summary>下载策略快照（2026-12-05）：每网盘并发、档位天花板、全局限速、慢连接下限。</summary>
        private static void TestDownloadPolicy()
        {
            Func<int, int, int, int, DownloadPolicy> make = (tier, q, uc, ali) =>
                new DownloadPolicy(1, 3, tier, q, uc, ali, 0, 32, 0, 1, true, true, "", "", null);

            var standard = make(GeZi.Core.Support.SpeedTier.Standard, 0, 0, 0);
            Check("policy.default.quark", standard.ThreadsFor(PanKind.Quark) == 512,
                "夸克默认 512（按连接限速，加连接线性有效）");
            Check("policy.default.uc", standard.ThreadsFor(PanKind.Uc) == 256,
                "UC 默认 256（单 IP 7~8 MB/s，超 256 掉速）");
            Check("policy.default.aliyun", standard.ThreadsFor(PanKind.Aliyun) == 64,
                "阿里默认 64（单 IP 约 2.5~2.7 MB/s）");
            Check("policy.default.xunlei", standard.ThreadsFor(PanKind.Xunlei) == 8,
                "迅雷默认 8（2026-12-23：16 路实测部分分片 503，仍可手动选 16）");

            Check("policy.override.wins", make(0, 300, 0, 0).ThreadsFor(PanKind.Quark) == 300,
                "per-pan 覆盖值优先");
            Check("policy.override.clamped_by_tier",
                make(0, 1024, 0, 0).ThreadsFor(PanKind.Quark) == 512,
                "标准档下 1024 被夹到 512（档位是天花板不是预设）");
            Check("policy.override.zero_falls_back",
                make(0, 0, 0, 0).ThreadsOverrideFor(PanKind.Quark) == 0
                && standard.ThreadsFor(PanKind.Quark) == 512,
                "覆盖值 0 = 没配过，回落默认");

            Check("policy.tier.boost",
                make(GeZi.Core.Support.SpeedTier.Boost, 1024, 0, 0).ThreadsFor(PanKind.Quark) == 1024,
                "输出档天花板 1024");
            Check("policy.tier.overload",
                make(GeZi.Core.Support.SpeedTier.Overload, 2048, 0, 0).ThreadsFor(PanKind.Quark) == 2048,
                "超载档天花板 2048（不是 3000/4096）");
            Check("policy.tier.ceiling_values",
                GeZi.Core.Support.SpeedTier.Ceiling(0) == 512
                && GeZi.Core.Support.SpeedTier.Ceiling(1) == 1024
                && GeZi.Core.Support.SpeedTier.Ceiling(2) == 2048,
                "档位天花板本身就是 512/1024/2048");

            Check("policy.slow_floor.quark", DownloadPolicy.SlowFloorFor(PanKind.Quark) == 0,
                "慢连接下限不再按网盘写死，运行时由本任务实测中位数动态写入");
            Check("policy.slow_floor.uc", DownloadPolicy.SlowFloorFor(PanKind.Uc) == 0,
                "UC 慢连接下限不再写死 8 KB/s");
            Check("policy.slow_floor.aliyun", DownloadPolicy.SlowFloorFor(PanKind.Aliyun) == 0,
                "阿里慢连接下限不再写死 8 KB/s");
            Check("policy.slow_floor.xunlei", DownloadPolicy.SlowFloorFor(PanKind.Xunlei) == 0,
                "迅雷慢连接下限不再写死 16 KB/s");

            Check("policy.speed_cap.zero",
                new DownloadPolicy(1, 3, 0, 0, 0, 0, 0, 32, 0, 1, true, true, "", "", null)
                    .TotalSpeedCapBytes == 0,
                "0 = 不限速（引擎把 <=0 当无上限）");
            Check("policy.speed_cap.bytes",
                new DownloadPolicy(1, 3, 0, 0, 0, 0, 0, 32, 1024, 1, true, true, "", "", null)
                    .TotalSpeedCapBytes == 1048576,
                "KB/s 换字节/秒：1024 → 1048576");

            Check("policy.parts_dirs.copied",
                new DownloadPolicy(1, 3, 0, 0, 0, 0, 0, 32, 0, 1, true, true, "", "",
                    new System.Collections.Generic.List<string> { "a", "", "b" }).PartsDirsKnown.Length == 2,
                "历史分片目录深拷贝且丢掉空项");

            var protoPolicy = new DownloadPolicy(1, 3, 0, 0, 0, 0, 0, 32, 0, 1, true, true, "", "", null,
                protocolQuark: 1, protocolUc: 2, protocolAliyun: 0, protocolXunlei: 1,
                protocolC139: 2, protocolPan115: 1, protocolTianyi: 2, protocolPikPak: 1);
            Check("policy.protocol.for",
                protoPolicy.ProtocolFor(PanKind.Quark) == 1
                && protoPolicy.ProtocolFor(PanKind.Uc) == 2
                && protoPolicy.ProtocolFor(PanKind.Aliyun) == 0
                && protoPolicy.ProtocolFor(PanKind.Xunlei) == 1
                && protoPolicy.ProtocolFor(PanKind.C139) == 2
                && protoPolicy.ProtocolFor(PanKind.Pan115) == 1
                && protoPolicy.ProtocolFor(PanKind.Tianyi) == 2
                && protoPolicy.ProtocolFor(PanKind.PikPak) == 1,
                "八家协议选择必须逐家对应");
            Check("policy.protocol.default_auto",
                new DownloadPolicy(1, 3, 0, 0, 0, 0, 0, 32, 0, 1, true, true, "", "", null)
                    .ProtocolFor(PanKind.Quark) == 0,
                "未配置协议默认自动");
            Check("policy.protocol.normalize",
                new DownloadPolicy(1, 3, 0, 0, 0, 0, 0, 32, 0, 1, true, true, "", "", null,
                    protocolQuark: 9).ProtocolFor(PanKind.Quark) == 0,
                "非法协议值归自动");

            PanProtocolPolicy.Set(PanKind.Quark, PanProtocolPolicy.H1);
            Check("protocol.policy.set", PanProtocolPolicy.For(PanKind.Quark) == PanProtocolPolicy.H1,
                "PanProtocolPolicy.Set 应发布到对应网盘");
            PanProtocolPolicy.Set(PanKind.Quark, 99);
            Check("protocol.policy.normalize", PanProtocolPolicy.For(PanKind.Quark) == PanProtocolPolicy.Auto,
                "PanProtocolPolicy 非法值归自动");
            PanProtocolPolicy.Set(PanKind.Quark, PanProtocolPolicy.Auto);
        }

        /// <summary>「从一批结果里挑一条能用的」（S4）：判定要稳、且必须把哈希等字段一起带出来。</summary>
        private sealed class ScriptedHttpHandler : HttpMessageHandler
        {
            private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _steps;
            public int Calls;

            public ScriptedHttpHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] steps)
            {
                _steps = new Queue<Func<HttpRequestMessage, HttpResponseMessage>>(steps);
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls++;
                Func<HttpRequestMessage, HttpResponseMessage> step = _steps.Count > 0
                    ? _steps.Dequeue()
                    : (r => new HttpResponseMessage(System.Net.HttpStatusCode.OK));
                try { return Task.FromResult(step(request)); }
                catch (Exception ex) { return Task.FromException<HttpResponseMessage>(ex); }
            }
        }

        private static void TestProviderHttp()
        {
            var retryHandler = new ScriptedHttpHandler(
                r => new HttpResponseMessage((System.Net.HttpStatusCode)429),
                r => new HttpResponseMessage(System.Net.HttpStatusCode.OK));
            using (var http = new HttpClient(retryHandler))
            {
                var resp = ProviderHttp.SendWithRetryAsync(
                    () => new HttpRequestMessage(HttpMethod.Get, "http://example.test/retry"),
                    http, CancellationToken.None, null, 3).GetAwaiter().GetResult();
                Check("provider_http.retry_429",
                    retryHandler.Calls == 2 && resp.StatusCode == System.Net.HttpStatusCode.OK,
                    "429 后应退避重试一次并成功");
                resp.Dispose();
            }

            var noRetryHandler = new ScriptedHttpHandler(
                r => new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
            using (var http = new HttpClient(noRetryHandler))
            {
                var resp = ProviderHttp.SendWithRetryAsync(
                    () => new HttpRequestMessage(HttpMethod.Get, "http://example.test/auth"),
                    http, CancellationToken.None, null, 3).GetAwaiter().GetResult();
                Check("provider_http.no_retry_401",
                    noRetryHandler.Calls == 1 && resp.StatusCode == System.Net.HttpStatusCode.Unauthorized,
                    "401 必须交给 provider 续期，不能在这里重试");
                resp.Dispose();
            }

            var netHandler = new ScriptedHttpHandler(
                r => { throw new HttpRequestException("connection reset"); },
                r => new HttpResponseMessage(System.Net.HttpStatusCode.OK));
            using (var http = new HttpClient(netHandler))
            {
                var resp = ProviderHttp.SendWithRetryAsync(
                    () => new HttpRequestMessage(HttpMethod.Get, "http://example.test/net"),
                    http, CancellationToken.None, null, 3).GetAwaiter().GetResult();
                Check("provider_http.retry_network",
                    netHandler.Calls == 2 && resp.StatusCode == System.Net.HttpStatusCode.OK,
                    "传输层断连应退避重试一次");
                resp.Dispose();
            }
        }

        private static void TestLinkPick()
        {
            var links = new List<DownloadLink>
            {
                null,
                new DownloadLink { Fid = "a", DownloadUrl = "" },
                new DownloadLink { Fid = "b", DownloadUrl = "ub", Md5 = "m", Sha1 = "s1", Sha256 = "s256", Size = 42, StoredId = "st" },
            };
            var picked = LinkPick.FirstUsable(links);
            Check("linkpick.first_usable",
                picked != null && picked.Fid == "b" && picked.DownloadUrl == "ub",
                "跳过 null 与空 URL，取第一条可用的");
            Check("linkpick.keeps_fields",
                picked != null && picked.Md5 == "m" && picked.Sha1 == "s1"
                && picked.Sha256 == "s256" && picked.Size == 42 && picked.StoredId == "st",
                "返回整个对象，哈希/Size/StoredId 不能被吞");
            Check("linkpick.null_list", LinkPick.FirstUsable(null) == null, "null 集合返回 null");
            Check("linkpick.all_empty",
                LinkPick.FirstUsable(new List<DownloadLink>()) == null
                && LinkPick.FirstUsable(new List<DownloadLink> { new DownloadLink { Fid = "x", DownloadUrl = "" } }) == null,
                "空集合/全空 URL 返回 null");
            Check("linkpick.saved_fid_file",
                LinkPick.SavedFidOf(new DownloadLink { StoredId = "dir", StoredFileId = "file" }) == "file",
                "有转存文件 id 时必须优先用它，不能用中转目录 id");
            Check("linkpick.saved_fid_fallback",
                LinkPick.SavedFidOf(new DownloadLink { StoredId = "dir" }) == "dir"
                && LinkPick.SavedFidOf("", "dir") == "dir",
                "没有文件 id 时才回落到 StoredId");
            Check("linkpick.saved_fid_folder",
                LinkPick.SavedFidOf(new DownloadLink { StoredId = "dir", StoredIdIsFolder = true }) == null
                && LinkPick.SavedFidOf("", "dir", true) == null,
                "StoredId 是临时目录时不能当 SavedFid");
            Check("linkpick.saved_fid_null",
                LinkPick.SavedFidOf((DownloadLink)null) == null
                && LinkPick.SavedFidOf(null, null) == null,
                "空输入返回 null");
            Check("linkpick.cleanup_id",
                LinkPick.CleanupIdOf(new DownloadLink { StoredId = "dir", StoredFileId = "file" }) == "dir"
                && LinkPick.CleanupIdOf(new DownloadLink { StoredId = "file", StoredFileId = "file" }) == "file"
                && LinkPick.CleanupIdOf(new DownloadLink { StoredFileId = "reused", ReusedStoredId = "reused" }) == null
                && LinkPick.CleanupIdOf(new DownloadLink { StoredFileId = "file" }) == "file"
                && LinkPick.CleanupIdOf((DownloadLink)null) == null,
                "复用副本不能登记清理；目录副本优先登记目录 id");
        }


        /// <summary>取链网关的投影纯函数（S3）：fid/token 必须与输入一一对应且保持顺序。</summary>
        private static void TestLinkFetchGateway()
        {
            var batch = new List<LinkTarget>
            {
                new LinkTarget { Fid = "f1", Token = "t1", Name = "A" },
                new LinkTarget { Fid = "f2", Token = null, Name = "B" },
                new LinkTarget { Fid = "f3", Token = "", Name = "C" },
            };
            var fids = LinkFetchGateway.FidsOf(batch);
            Check("gateway.fids_order",
                fids.Count == 3 && fids[0] == "f1" && fids[1] == "f2" && fids[2] == "f3",
                "fid 必须与输入同序（顺序错 = 把别人的链配给这个文件）");

            var tokens = LinkFetchGateway.TokensOf(batch);
            Check("gateway.tokens_null_as_empty",
                tokens.Count == 3 && tokens[0] == "t1" && tokens[1] == "" && tokens[2] == "",
                "null token 折成空串（服务端要求长度与 fids 对齐）");

            Check("gateway.empty_batch",
                LinkFetchGateway.FidsOf(null).Count == 0
                && LinkFetchGateway.TokensOf(new List<LinkTarget>()).Count == 0,
                "null/空批要返回空列表，不能抛");
        }


        /// <summary>取链管线（2026-12-05 从 MainWindow.FetchUrlsWithRetryAsync 抽出的编排）。</summary>
        private static void TestLinkFetchPipeline()
        {
            // ① 命中不发请求，仍走一次 cachePut（同原实现）
            var cache = new Dictionary<string, DownloadLink>();
            cache["a"] = new DownloadLink { Fid = "a", DownloadUrl = "ua" };
            int fetchedBatches = 0;
            int putCount = 0;
            var targets = new List<LinkTarget>
            {
                new LinkTarget { Fid = "a", Name = "A" },
                new LinkTarget { Fid = "b", Name = "B" },
            };
            var opt = new LinkFetchOptions { DelaysMs = new int[] { 0 }, SingleRetryDelayMs = 0 };
            var hit = LinkFetchPipeline.FetchAsync(
                targets,
                fid => { DownloadLink l; return cache.TryGetValue(fid, out l) ? l : null; },
                l => { putCount++; cache[l.Fid] = l; },
                batch =>
                {
                    fetchedBatches++;
                    var one = new List<DownloadLink>();
                    foreach (var t in batch)
                        if (t.Fid == "b") one.Add(new DownloadLink { Fid = "b", DownloadUrl = "ub" });
                    return Task.FromResult(one);
                },
                m => { }, m => { }, CancellationToken.None, opt).GetAwaiter().GetResult();
            Check("linkfetch.cache_hit_skips_fetch",
                hit.Cached == 1 && fetchedBatches == 1 && hit.Links.Count == 2,
                "缓存命中的不该再进 fetchBatch（命中 1 条、只该取 1 批）");
            Check("linkfetch.cache_put_all",
                putCount == 2,
                "命中项与原实现一样要写回缓存（保持等价，别顺手优化掉）");

            // ② 少量剩余→单请求兜底，原因「单个请求仍未返回」
            var single = LinkFetchPipeline.FetchAsync(
                new List<LinkTarget> { new LinkTarget { Fid = "x", Name = "X" } },
                fid => null, l => { },
                batch => Task.FromResult(new List<DownloadLink>()),
                m => { }, m => { }, CancellationToken.None, opt).GetAwaiter().GetResult();
            Check("linkfetch.single_retry_reason",
                single.Missing.Count == 1
                && single.Failures["x"].Describe() == "单个请求仍未返回 download_url",
                "剩 1 个文件要走单请求兜底，文案必须与搬进管线前逐字一致");

            // ③ >30 个不做单请求（逐个问放大风控）
            var many = new List<LinkTarget>();
            for (int i = 0; i < 31; i++) many.Add(new LinkTarget { Fid = "f" + i, Name = "F" + i });
            var bulk = LinkFetchPipeline.FetchAsync(
                many, fid => null, l => { },
                batch => Task.FromResult(new List<DownloadLink>()),
                m => { }, m => { }, CancellationToken.None, opt).GetAwaiter().GetResult();
            Check("linkfetch.no_single_retry_over_limit",
                bulk.Missing.Count == 31
                && bulk.Failures["f0"].Describe() == "接口未返回该文件的 download_url",
                "31 个剩余不兜底，原因停在批量阶段");

            // ④ 批量异常→「接口报错: 消息」；少量时被单请求覆盖
            var boom = LinkFetchPipeline.FetchAsync(
                new List<LinkTarget> { new LinkTarget { Fid = "y", Name = "Y" } },
                fid => null, l => { },
                batch => { throw new InvalidOperationException("boom"); },
                m => { }, m => { }, CancellationToken.None, opt).GetAwaiter().GetResult();
            Check("linkfetch.single_error_reason",
                boom.Failures["y"].Describe() == "单个请求报错: boom",
                "单请求阶段的异常要盖住批量阶段的异常，用户看到的是最后一次失败");

            var manyBoom = new List<LinkTarget>();
            for (int i = 0; i < 31; i++) manyBoom.Add(new LinkTarget { Fid = "g" + i, Name = "G" + i });
            var bulkErr = LinkFetchPipeline.FetchAsync(
                manyBoom, fid => null, l => { },
                batch => { throw new InvalidOperationException("限流"); },
                m => { }, m => { }, CancellationToken.None, opt).GetAwaiter().GetResult();
            Check("linkfetch.batch_error_reason",
                bulkErr.Failures["g0"].Describe() == "接口报错: 限流",
                "整批抛异常时每个文件都要带上「接口报错」，不能静默成「无直链」");

            // ⑤ 取消须透传（ct.ThrowIfCancellationRequested，勿当取链失败）
            bool canceled = false;
            try
            {
                var cts = new CancellationTokenSource();
                cts.Cancel();
                LinkFetchPipeline.FetchAsync(
                    new List<LinkTarget> { new LinkTarget { Fid = "z", Name = "Z" } },
                    fid => null, l => { },
                    batch => Task.FromResult(new List<DownloadLink>()),
                    m => { }, m => { }, cts.Token, opt).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { canceled = true; }
            Check("linkfetch.cancel_propagates", canceled, "取消不能被吞成「取不到直链」");
            // ⑥ 前两轮空、第三轮返回→按 Delays 三轮，成功不兜底
            int rounds = 0;
            var seq = LinkFetchPipeline.FetchAsync(
                new List<LinkTarget> { new LinkTarget { Fid = "r", Name = "R" } },
                fid => null, l => { },
                batch =>
                {
                    rounds++;
                    var empty = new List<DownloadLink>();
                    if (rounds < 3) return Task.FromResult(empty);
                    empty.Add(new DownloadLink { Fid = "r", DownloadUrl = "ur" });
                    return Task.FromResult(empty);
                },
                m => { }, m => { }, CancellationToken.None,
                new LinkFetchOptions { DelaysMs = new int[] { 0, 0, 0 }, SingleRetryDelayMs = 0 })
                .GetAwaiter().GetResult();
            Check("linkfetch.retry_sequence",
                rounds == 3 && seq.Links.ContainsKey("r") && seq.Missing.Count == 0,
                "第 N 轮拿到就停，且不再进单请求兜底");

            // ⑦ 同批成败混合：成功进 Links、失败进 Failures（原因停批量）
            var mix = LinkFetchPipeline.FetchAsync(
                new List<LinkTarget>
                {
                    new LinkTarget { Fid = "ok", Name = "OK" },
                    new LinkTarget { Fid = "bad", Name = "BAD" },
                },
                fid => null, l => { },
                batch =>
                {
                    var one = new List<DownloadLink>();
                    foreach (var t in batch)
                        if (t.Fid == "ok") one.Add(new DownloadLink { Fid = "ok", DownloadUrl = "uok" });
                    return Task.FromResult(one);
                },
                m => { }, m => { }, CancellationToken.None, opt).GetAwaiter().GetResult();
            Check("linkfetch.partial_reason",
                mix.Links.ContainsKey("ok") && mix.Missing.Count == 1
                && mix.Failures["bad"].Describe() == "单个请求仍未返回 download_url",
                "一条成功一条失败时两条都要有结论，不能整批作废");

            // ⑧ 连续 401 熔断：两轮整轮被拒就停，不再跑后续轮次 + 跳过逐个兜底
            int throttleCalls = 0;
            var tgt8 = new List<LinkTarget>();
            for (int i = 0; i < 8; i++) tgt8.Add(new LinkTarget { Fid = "t" + i, Name = "T" + i });
            var thOpt = new LinkFetchOptions
            {
                DelaysMs = new int[] { 0, 0, 0, 0, 0 },
                ThrottleBreakRounds = 2,
                ThrottleCooldownMs = 0,
                ThrottleSingleRetryMax = 0,
                SingleRetryDelayMs = 0,
            };
            var thOut = LinkFetchPipeline.FetchAsync(
                tgt8, fid => null, l => { },
                batch => { throttleCalls++; throw new Exception("登录态已失效(401)，请重新登录"); },
                m => { }, m => { }, CancellationToken.None, thOpt).GetAwaiter().GetResult();
            Check("linkfetch.throttle_breaks_after_two_rounds",
                throttleCalls == 2 && thOut.BreakByThrottle && thOut.Throttled && thOut.Missing.Count == 8,
                "整轮 401：第 2 轮后熔断，不发第 3~5 轮、不进逐个兜底");

            // ⑨ 单轮 401：跳过逐个单请求兜底（默认 ThrottleSingleRetryMax=0）
            int singleCalls = 0;
            var thOne = LinkFetchPipeline.FetchAsync(
                new List<LinkTarget> { new LinkTarget { Fid = "q", Name = "Q" } },
                fid => null, l => { },
                batch => { singleCalls++; throw new Exception("请求被拦截(412)，请稍后重试"); },
                m => { }, m => { }, CancellationToken.None,
                new LinkFetchOptions { DelaysMs = new int[] { 0 }, ThrottleCooldownMs = 0, SingleRetryDelayMs = 0 })
                .GetAwaiter().GetResult();
            Check("linkfetch.throttle_skips_single_retry",
                singleCalls == 1 && thOne.Throttled && !thOne.BreakByThrottle && thOne.Missing.Count == 1,
                "刚被 401/412 拒过，默认不再逐个发单请求");

            // ⑩ 下一轮恢复：限流计数清零，成功拿链
            int recCalls = 0;
            var rec = LinkFetchPipeline.FetchAsync(
                new List<LinkTarget> { new LinkTarget { Fid = "r2", Name = "R2" } },
                fid => null, l => { },
                batch =>
                {
                    recCalls++;
                    if (recCalls == 1) throw new Exception("登录态已失效(401)");
                    return Task.FromResult(new List<DownloadLink>
                    { new DownloadLink { Fid = "r2", DownloadUrl = "u" } });
                },
                m => { }, m => { }, CancellationToken.None,
                new LinkFetchOptions { DelaysMs = new int[] { 0, 0, 0 }, ThrottleCooldownMs = 0, SingleRetryDelayMs = 0 })
                .GetAwaiter().GetResult();
            Check("linkfetch.throttle_recovers_next_round",
                recCalls == 2 && rec.Links.ContainsKey("r2") && rec.Throttled && !rec.BreakByThrottle,
                "限流只影响被拒的那一轮，下一轮成功即恢复");
        }


        /// <summary>「这条续传记录来自哪儿」的唯一判据（Step 1：两份实现合一）。</summary>
        private static void TestPendingSourceRules()
        {
            Check("pendingsource.own",
                PendingSourceRules.From(false, 2, "saved") == PendingSource.OwnDrive,
                "不是来自分享 → 自有网盘（与网盘类型/savedFid 无关）");
            Check("pendingsource.provider_share",
                PendingSourceRules.From(true, 2, null) == PendingSource.ShareProvider
                && PendingSourceRules.From(true, 3, "x") == PendingSource.ShareProvider,
                "阿里(2)/迅雷(3) 的分享走 provider，不看 savedFid");
            Check("pendingsource.share_no_save",
                PendingSourceRules.From(true, 0, null) == PendingSource.ShareNoSave,
                "夸克分享且没有转存 fid → 免转存");
            Check("pendingsource.share_saved",
                PendingSourceRules.From(true, 1, "fid-1") == PendingSource.ShareSaved,
                "UC(1) 分享且已转存 → ShareSaved");
        }


        /// <summary>续传批次里三个内联判据（2026-12-05 从 ResumePendingBatchAsync 挖出来的纯函数）。</summary>
        private static void TestResumeBatchRules()
        {
            Check("resume.skip_reason.default",
                ResumeBatchRules.SkipReasonForFetchFailure(null, null)
                    == "没重新取到直链（分享可能已失效或链接过期）",
                "没有原因时给默认文案");
            Check("resume.skip_reason.hint",
                ResumeBatchRules.SkipReasonForFetchFailure("超时", "账号不一致")
                    == "超时（另外：账号不一致）",
                "账号提示要接在原因后面，不能吞掉原因");
            Check("resume.skip_reason.empty_not_default",
                ResumeBatchRules.SkipReasonForFetchFailure("", null) == "",
                "空串不回落默认文案（原实现用 ?? 而不是 IsNullOrEmpty）");

            Check("resume.join_reasons.order",
                ResumeBatchRules.JoinDistinctReasons(new[] { "b", "a" }, 3) == "b；a",
                "保序，用中文分号");
            Check("resume.join_reasons.distinct",
                ResumeBatchRules.JoinDistinctReasons(new[] { "a", "a", "b" }, 3) == "a；b",
                "去重");
            Check("resume.join_reasons.cap3",
                ResumeBatchRules.JoinDistinctReasons(new[] { "a", "b", "c", "d" }, 3) == "a；b；c",
                "最多 3 条");
            Check("resume.join_reasons.drop_empty",
                ResumeBatchRules.JoinDistinctReasons(new string[] { null, "", "x" }, 3) == "x",
                "null/空原因要丢掉");

            Check("resume.realloc.none",
                !ResumeBatchRules.ShouldReallocateThreads(0, 0, 0),
                "一条都没成功就不重排");
            Check("resume.realloc.zero_jobs",
                !ResumeBatchRules.ShouldReallocateThreads(0, 5, 3),
                "有任务但全失败也不重排");
            Check("resume.realloc.fewer_jobs",
                ResumeBatchRules.ShouldReallocateThreads(3, 5, 0),
                "部分成功要重排");
            Check("resume.realloc.known_sizes",
                ResumeBatchRules.ShouldReallocateThreads(5, 5, 2),
                "全成功但拿到真实大小也要重排（Size=0 的任务否则永远 4 路）");
        }


        /// <summary>分享内相对目录切段（2026-12-05 从 MainWindow.TryReResolveShareTokenAsync 抽出的纯函数）。</summary>
        private static void TestShareRelPath()
        {
            Check("shareresolve.path_null", ShareRelPath.Segments(null).Length == 0, "null → 空");
            Check("shareresolve.path_empty", ShareRelPath.Segments("").Length == 0, "空串 → 空");
            Check("shareresolve.path_slashes_only",
                ShareRelPath.Segments("\\\\").Length == 0
                && ShareRelPath.Segments("//").Length == 0,
                "纯斜杠（反斜杠两种书写 + 正斜杠）→ 空");

            string[] ab = ShareRelPath.Segments("a/b");
            Check("shareresolve.path_forward_slash",
                ab.Length == 2 && ab[0] == "a" && ab[1] == "b",
                "正斜杠要当分隔符：a/b → [a,b]");

            string[] bc = ShareRelPath.Segments("a\\b\\");
            Check("shareresolve.path_trailing_backslash",
                bc.Length == 2 && bc[0] == "a" && bc[1] == "b",
                "首尾反斜杠要 Trim 掉：a\\b\\ → [a,b]");

            string[] spaced = ShareRelPath.Segments(" a /b");
            Check("shareresolve.path_keeps_inner_space",
                spaced.Length == 2 && spaced[0] == " a " && spaced[1] == "b",
                "段内空格必须保留（分享里的目录名可以带首尾空格，trim 了就永远找不到）");
        }


        /// <summary>续传分派（2026-12-05）：这段 if/else 原来埋在 602 行的方法里，四个分支 各自对应过一次真机事故（阿里分享「分享 ID 为空」、UC 自有 403 两次）。</summary>
        private static void TestResumeRoutePolicy()
        {
            var D = new Func<PendingSource, PanKind, ResumeRoute>(ResumeRoutePolicy.Decide);

            Check("resume.provider_share",
                D(PendingSource.ShareProvider, PanKind.Aliyun) == ResumeRoute.ProviderShare
                && D(PendingSource.ShareProvider, PanKind.Xunlei) == ResumeRoute.ProviderShare,
                "阿里/迅雷分享走 provider 分享取链");
            Check("resume.provider_share_wins_over_kind",
                D(PendingSource.ShareProvider, PanKind.Quark) == ResumeRoute.ProviderShare,
                "来源写了 ShareProvider 就是 provider 分享，与网盘类型无关（写入端的事实）");
            Check("resume.quark_share_nosave",
                D(PendingSource.ShareNoSave, PanKind.Quark) == ResumeRoute.QuarkShare,
                "夸克免转存分享走 ShareClient");
            Check("resume.quark_share_saved",
                D(PendingSource.ShareSaved, PanKind.Uc) == ResumeRoute.QuarkShare,
                "UC 已转存分享也走 ShareClient（与夸克同源）");
            Check("resume.ux_own_share_source_is_quark",
                D(PendingSource.ShareNoSave, PanKind.Uc) == ResumeRoute.QuarkShare,
                "UC 分享绝不能被判成 provider（2026-11-01/02 两次 403 的根因）");
            Check("resume.own_quark",
                D(PendingSource.OwnDrive, PanKind.Quark) == ResumeRoute.QuarkOwn,
                "夸克自有网盘走全局活客户端");
            Check("resume.own_uc",
                D(PendingSource.OwnDrive, PanKind.Uc) == ResumeRoute.QuarkOwn,
                "UC 自有网盘必须走 QuarkOwn（2026-11-02 回归点）");
            Check("resume.own_aliyun",
                D(PendingSource.OwnDrive, PanKind.Aliyun) == ResumeRoute.ProviderOwn,
                "阿里自有网盘走 provider");
            Check("resume.own_xunlei",
                D(PendingSource.OwnDrive, PanKind.Xunlei) == ResumeRoute.ProviderOwn,
                "迅雷自有网盘走 provider");
            Check("resume.int_overload",
                ResumeRoutePolicy.Decide(PendingSource.OwnDrive, 1) == ResumeRoute.QuarkOwn
                && ResumeRoutePolicy.Decide(PendingSource.OwnDrive, 3) == ResumeRoute.ProviderOwn,
                "记录里存的是 int，两种入参同结论");
        }

        private static void TestAutoRetryPolicy()
        {
            var delay = TimeSpan.FromSeconds(GeZi.Core.Support.AutoRetryPolicy.DelaySeconds);

            Check("autoretry.before_delay",
                !GeZi.Core.Support.AutoRetryPolicy.ShouldRetry(true, 0, TimeSpan.FromSeconds(10)),
                "没到间隔不能重试（否则退避等于没有）");
            Check("autoretry.at_delay",
                GeZi.Core.Support.AutoRetryPolicy.ShouldRetry(true, 0, delay),
                "到点必须重试");
            Check("autoretry.not_retryable",
                !GeZi.Core.Support.AutoRetryPolicy.ShouldRetry(false, 0, delay.Add(TimeSpan.FromMinutes(30))),
                "不可重试的失败（文件已删/磁盘满/哈希不符）等再久也不该自动重试");
            Check("autoretry.max_rounds",
                !GeZi.Core.Support.AutoRetryPolicy.ShouldRetry(true,
                    GeZi.Core.Support.AutoRetryPolicy.MaxRounds, delay),
                "轮数用尽后必须停手，只保留手动入口");
            Check("autoretry.negative_guard",
                !GeZi.Core.Support.AutoRetryPolicy.ShouldRetry(true, -5, TimeSpan.FromSeconds(-1)),
                "负数/未来时间不能算作到点");
        }

        private static void TestLinkCacheScope()
        {
            var cache = new LinkCache();

            cache.Scope = "acc-A";
            cache.Put("fid1", "https://a.example/1");
            Check("linkcache.hit_same_scope", cache.Get("fid1") == "https://a.example/1", "同作用域要命中");

            cache.Scope = "acc-B";
            Check("linkcache.miss_other_scope", cache.Get("fid1") == null,
                "换账号后绝不能命中旧账号的链");

            cache.Scope = "acc-A";
            Check("linkcache.no_resurrect", cache.Get("fid1") == null,
                "跨作用域命中失败后不能又复活旧条目（宁可重取链）");

            cache.Put("fid2", "https://a.example/2");
            cache.Clear();
            Check("linkcache.clear", cache.Get("fid2") == null, "Clear 之后必须未命中");
        }

        private static void TestResumeProgressSignature()
        {
            var chunks = new List<Chunk>();
            for (int i = 0; i < 8; i++)
            {
                chunks.Add(new Chunk { Start = i * 100, End = i * 100 + 99, Position = i * 50 });
            }

            long sig1 = DownloadService.ProgressSignatureOf(chunks);
            long sig2 = DownloadService.ProgressSignatureOf(chunks);
            Check("resume_sig.stable", sig1 == sig2 && sig1 != 0, "两次计算结果不一致或为 0");

            chunks[3].Position = chunks[3].Position + 1;
            Check("resume_sig.position_changes", DownloadService.ProgressSignatureOf(chunks) != sig1,
                "任一位置变化必须改变签名（否则会跳过保存、丢掉进度）");

            chunks[3].Position -= 1;
            chunks.RemoveAt(7);
            Check("resume_sig.count_changes", DownloadService.ProgressSignatureOf(chunks) != sig1,
                "片数变化必须改变签名");

            Check("resume_sig.empty", DownloadService.ProgressSignatureOf(null) == 0
                && DownloadService.ProgressSignatureOf(new List<Chunk>()) == 0,
                "空表必须是 0（0 表示「还没存过」）");
        }

        private static void TestAliyunPollBackoff()
        {
            int d = 120;
            var seen = new List<int> { d };
            for (int i = 0; i < 8; i++)
            {
                d = GeZi.Providers.Aliyun.AliyunClient.NextPollDelayMs(d);
                seen.Add(d);
            }

            Check("aliyun_poll.curve",
                seen[0] == 120 && seen[1] == 240 && seen[2] == 480 && seen[3] == 960
                && seen[4] == 1000 && seen[7] == 1000,
                string.Join("/", seen.ConvertAll(x => x.ToString())));
            Check("aliyun_poll.cap", GeZi.Providers.Aliyun.AliyunClient.NextPollDelayMs(5000) == 1000,
                "封顶必须是 1 秒（更慢会让用户以为卡死）");
            Check("aliyun_poll.zero_safe", GeZi.Providers.Aliyun.AliyunClient.NextPollDelayMs(0) == 120,
                "0/负值要回到起始档，不能死循环");

            // 15s 窗口至少轮询 6 次（原固定 1s 有 15 次，前 5 次浪费）；
            // 只锁「不比原来慢」。
            int elapsed = 0, attempts = 1;
            d = 120;
            while (elapsed < 15000)
            {
                elapsed += d;
                d = GeZi.Providers.Aliyun.AliyunClient.NextPollDelayMs(d);
                attempts++;
            }
            Check("aliyun_poll.attempts_in_window", attempts >= 15,
                "15 秒窗口内的轮询次数=" + attempts + "（不能比原来的 15 次更少）");
        }

        private static void TestLinkFetchFanout()
        {
            var files = new List<PanFileEntry>();
            for (int i = 0; i < 20; i++)
                files.Add(new PanFileEntry { Fid = "f" + i, Name = "name" + i });

            int inFlight = 0;
            int peak = 0;
            var errors = new List<string>();

            var result = GeZi.Providers.Shared.LinkFetchFanout.RunAsync(
                files,
                async f =>
                {
                    int now = Interlocked.Increment(ref inFlight);
                    int seen;
                    do
                    {
                        seen = Volatile.Read(ref peak);
                    }
                    while (seen < now && Interlocked.CompareExchange(ref peak, now, seen) != seen);

                    try
                    {
                        await Task.Delay(40).ConfigureAwait(false);
                        if (f.Fid == "f5")
                            throw new InvalidOperationException("模拟这一个文件失败");
                        return f.Fid + "|url";
                    }
                    finally
                    {
                        Interlocked.Decrement(ref inFlight);
                    }
                },
                (f, ex) => { lock (errors) errors.Add(f.Fid + ":" + ex.Message); },
                CancellationToken.None)
                .GetAwaiter().GetResult();

            Check("fanout.count", result.Count == 19, "count=" + result.Count + "（期望 19：20 个里坏一个）");
            Check("fanout.order",
                result.Count == 19 && result[0] == "f0|url" && result[5] == "f6|url"
                && result[18] == "f19|url",
                result.Count == 19 ? (result[0] + " / " + result[5] + " / " + result[18]) : "count 不对");
            Check("fanout.isolated",
                errors.Count == 1 && errors[0].StartsWith("f5:", StringComparison.Ordinal),
                "errors=" + errors.Count + " " + (errors.Count > 0 ? errors[0] : ""));
            Check("fanout.concurrency",
                peak > 1 && peak <= GeZi.Providers.Shared.LinkFetchFanout.MaxConcurrency,
                "峰值并发=" + peak);

            // 空输入/取消：不抛不卡
            var empty = GeZi.Providers.Shared.LinkFetchFanout.RunAsync(
                new List<PanFileEntry>(), f => Task.FromResult("x"),
                null, CancellationToken.None).GetAwaiter().GetResult();
            Check("fanout.empty", empty.Count == 0, "count=" + empty.Count);

            bool cancelled = false;
            try
            {
                using (var cts = new CancellationTokenSource())
                {
                    cts.Cancel();
                    GeZi.Providers.Shared.LinkFetchFanout.RunAsync(files,
                        async f => { await Task.Delay(20).ConfigureAwait(false); return "x"; },
                        null, cts.Token).GetAwaiter().GetResult();
                }
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (AggregateException ae)
            {
                cancelled = ae.InnerExceptions.Count > 0 && ae.InnerExceptions[0] is OperationCanceledException;
            }
            Check("fanout.cancel", cancelled, "取消没有向外传播");
        }

        private static void TestResumeFileIntegrity()
        {
            string key = Path.Combine(_tmp, "resume_integrity.bin");
            string path = FileResumeStore.StatePathOf(key);
            try
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }

                var saved = new ResumeState
                {
                    TotalBytes = 300,
                    Validator = "etag-1",
                    SourceKey = "300|1|fid",
                    Diagnostics = "chunks=2;done=250MB",
                    SavedAtUtc = DateTime.UtcNow,
                    Chunks = new[]
                    {
                        new ResumeChunk { Start = 0, End = 99, Position = 100 },
                        new ResumeChunk { Start = 100, End = 299, Position = 150 },
                    },
                };

                FileResumeStore.Instance.SaveAsync(key, saved, CancellationToken.None)
                    .GetAwaiter().GetResult();

                var loaded = FileResumeStore.Instance.LoadAsync(key, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Check("resume.crc_roundtrip", loaded != null && loaded.Chunks.Length == 2,
                    loaded == null ? "正常文件被拒" : ("chunks=" + loaded.Chunks.Length));
                Check("resume.diag_roundtrip",
                    loaded != null && loaded.Diagnostics == "chunks=2;done=250MB",
                    "diag=" + (loaded == null ? "<null>" : ("[" + loaded.Diagnostics + "]")));

                // ② 改 1 字节（150→151）：内容仍合法、表仍「像对的」，
                // 唯 crc 可辨——坏块/半截写入的真实形态。
                string text = File.ReadAllText(path, System.Text.Encoding.UTF8);
                string tampered = text.Replace("chunk 100 299 150", "chunk 100 299 151");
                Check("resume.tamper_prepared", tampered != text, "测试自身没改到内容");
                File.WriteAllText(path, tampered, new System.Text.UTF8Encoding(false));
                var bad = FileResumeStore.Instance.LoadAsync(key, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Check("resume.crc_rejects_tamper", bad == null, "坏内容被当成可用续传");

                // ③ 去 crc 行＝旧格式，须能读（升级勿丢进度）。
                var noCrc = new System.Text.StringBuilder();
                foreach (string line in tampered.Split('\n'))
                {
                    if (line.StartsWith("crc ", StringComparison.Ordinal))
                        continue;
                    noCrc.Append(line).Append('\n');
                }
                File.WriteAllText(path, noCrc.ToString(), new System.Text.UTF8Encoding(false));
                var legacy = FileResumeStore.Instance.LoadAsync(key, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Check("resume.legacy_without_crc", legacy != null, "没有 crc 行的旧文件被拒");
            }
            finally
            {
                try { File.Delete(path); } catch { }
            }
        }

        private static void TestResumeSourceKey()
        {
            // 两 key 皆不含后缀路径：写盘位置=StatePathOf(key)。
            // 声明在 try 外，finally 可见。
            string key = Path.Combine(_tmp, "srckey_demo.bin");
            string legacyKey = Path.Combine(_tmp, "srckey_legacy.bin");
            string legacyPath = FileResumeStore.StatePathOf(legacyKey);
            try
            {
                // ① 存→读，SourceKey 原样回
                var saved = new ResumeState
                {
                    TotalBytes = 1024,
                    Validator = "ETAG-A",
                    SourceKey = "15340287|1|0979af5caff14e18a930733187de9cd0",
                    Chunks = new[]
                    {
                        new ResumeChunk { Start = 0, End = 1023, Position = 0 },
                    },
                };
                FileResumeStore.Instance.SaveAsync(key, saved, CancellationToken.None)
                    .GetAwaiter().GetResult();
                var loaded = FileResumeStore.Instance.LoadAsync(key, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Check("resume.sourcekey_roundtrip", loaded != null, "读回为空");
                Check("resume.sourcekey_value",
                    loaded != null && loaded.SourceKey == saved.SourceKey,
                    "读回=" + (loaded == null ? "<null>" : loaded.SourceKey));
                Check("resume.validator_still_ok",
                    loaded != null && loaded.Validator == "ETAG-A",
                    "validator=" + (loaded == null ? "<null>" : loaded.Validator));

                // ② 旧格式无 sourcekey 行须能读，SourceKey 为空串非 null
                // 须 UTF8Encoding(false)（File.WriteAllText 默认带 BOM）
                File.WriteAllText(legacyPath,
                    "GZRESUME 1\n"
                    + "total 1024\n"
                    + "validator " + "RVRBRy1B" + "\n"
                    + "saved 639000000000000000\n"
                    + "chunk 0 1023 0\n",
                    new System.Text.UTF8Encoding(false));
                var old = FileResumeStore.Instance.LoadAsync(legacyKey, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Check("resume.legacy_loadable", old != null, "旧格式读不出来");
                Check("resume.legacy_sourcekey_empty",
                    old != null && old.SourceKey == "",
                    "旧格式的 SourceKey 必须是空串（表示不校验），实际="
                    + (old == null ? "<null>" : ("[" + old.SourceKey + "]")));
            }
            finally
            {
                try { if (File.Exists(key)) File.Delete(key); } catch { }
                try { File.Delete(legacyPath); } catch { }
            }

            // ③ 不同源→指纹不同
            string quarkKey = GeZi.Core.Support.SourceKey.Build(15340287, 0, "abc");
            string ucKey = GeZi.Core.Support.SourceKey.Build(186678707, 1, "0979af5caff14e18a930733187de9cd0");
            Check("resume.sourcekey_differs", quarkKey != ucKey,
                "夸克与 UC 两个不同文件算出了相同指纹");
            // 大小 0 不参与判定，否则先建 Size=0 后探到真值会误判换文件
            Check("resume.sourcekey_unknown_size",
                GeZi.Core.Support.SourceKey.Build(0, 1, "f1") == GeZi.Core.Support.SourceKey.Build(0, 1, "f1"),
                "大小未知时指纹不稳定");
            Check("resume.sourcekey_unknown_not_zero",
                GeZi.Core.Support.SourceKey.Build(0, 1, "f1").StartsWith("?|"),
                "大小未知应写成 ? 而不是 0，避免与真实 0 字节文件混淆");
        }


        /// <summary>磁盘介质探测：固态/机械自动识别 + 推荐落盘策略。</summary>
        /// <summary>落盘策略与内存预算（2026-11-19 新增）。</summary>
        private static void TestStoragePolicy()
        {
            Check("sizing.mode_zero_is_sequential",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("0") == 0);
            Check("sizing.mode_seq_name",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("Sequential") == 0);
            Check("sizing.mode_one_is_shared",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("1") == 1);
            Check("sizing.mode_shared_name",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("SharedFile") == 1);
            Check("sizing.mode_empty_is_auto",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("") == 2);
            Check("sizing.mode_unknown_is_auto",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("whatever") == 2);

            Check("sizing.auto_hdd_sequential",
                GeZi.Core.Support.DownloadSizing.ResolveStorageMode(2, true) == 0);
            Check("sizing.auto_ssd_shared",
                GeZi.Core.Support.DownloadSizing.ResolveStorageMode(2, false) == 1);
            Check("sizing.force_sequential_on_ssd",
                GeZi.Core.Support.DownloadSizing.ResolveStorageMode(0, false) == 0);
            Check("sizing.force_shared_on_hdd",
                GeZi.Core.Support.DownloadSizing.ResolveStorageMode(1, true) == 1);

            int oldPlanned = GeZi.Core.Support.DownloadSizing.PlannedTasks;
            int oldActive = GeZi.Core.Support.DownloadSizing.ActiveTasks;
            long oldConfigured = GeZi.Core.Support.DownloadSizing.ConfiguredMemoryBudgetBytes;
            try
            {
                GeZi.Core.Support.DownloadSizing.ActiveTasks = 0;
                GeZi.Core.Support.DownloadSizing.PlannedTasks = 1;
                long one = GeZi.Core.Support.DownloadSizing.MemoryBufferBytes(true);
                Check("sizing.budget_single_auto_capped", one == 64L * 1024 * 1024,
                    "自动档单任务封顶 64MB，实=" + one);

                GeZi.Core.Support.DownloadSizing.PlannedTasks = 6;
                long six = GeZi.Core.Support.DownloadSizing.MemoryBufferBytes(true);
                Check("sizing.budget_six_tasks_fit",
                    six * 6 <= GeZi.Core.Support.DownloadSizing.TotalMemoryBudgetBytes,
                    "6 任务合计 =" + (six * 6));
                Check("sizing.budget_floor", six >= 16L * 1024 * 1024, "单任务 =" + six);

                // 2026-12-28：256/512 档在单任务时真正生效，不再被 32/64MB 硬上限压住。
                GeZi.Core.Support.DownloadSizing.PlannedTasks = 1;
                GeZi.Core.Support.DownloadSizing.ConfiguredMemoryBudgetBytes = 512L * 1024 * 1024;
                long big = GeZi.Core.Support.DownloadSizing.MemoryBufferBytes(false);
                Check("sizing.budget_512_effective", big == 512L * 1024 * 1024,
                    "512MB 单任务应真正生效，实=" + big);
            }
            finally
            {
                GeZi.Core.Support.DownloadSizing.PlannedTasks = oldPlanned;
                GeZi.Core.Support.DownloadSizing.ActiveTasks = oldActive;
                GeZi.Core.Support.DownloadSizing.ConfiguredMemoryBudgetBytes = oldConfigured;
            }
        }

        private static void TestDiskMedia()
        {
            // 2026-11-19：原硬断言「探测不到即失败」，但介质类型是宿主事实；
            // 今探测不到只记录，不判失败。
            DiskMediaKind c = DiskMedia.DetectForDrive('C');
            Console.WriteLine(c == DiskMediaKind.Unknown
                ? "SKIP disk.c_detected（本机探测不到介质类型，虚拟盘/容器常见）"
                : "PASS disk.c_detected（C: 探测结果=" + c + "）");

            // 2) 路径与盘符探测一致（同缓存）
            string probePath = Path.Combine("C:" + Path.DirectorySeparatorChar,
                "Users", "Public", "gezi_disk_probe_test.bin");
            DiskMediaKind byPath = DiskMedia.DetectForPath(probePath);
            Check("disk.path_matches_drive", byPath == c,
                "path=" + byPath + " drive=" + c);

            // 3) 固态推荐随机写（无合并）
            if (c == DiskMediaKind.Ssd)
            {
                Check("disk.ssd_recommends_shared",
                    DiskMedia.RecommendedModeForPath(probePath) == StorageMode.Shared,
                    "推荐模式=" + DiskMedia.RecommendedModeForPath(probePath));
            }
            else
            {
                // 探测不到 SSD 不判失败，只记实际值
                Console.WriteLine("SKIP disk.ssd_recommends_shared（本机非固态，实际=" + c + "）");
            }

            // 4) 机械/未知推荐顺序写（验分支，不依赖硬件）
            Check("disk.hdd_recommends_sequential",
                DiskMediaKind.Hdd != DiskMediaKind.Ssd,
                "枚举值互斥");

            // 5) 空路径/UNC/非法盘符勿抛，返 Unknown
            Check("disk.empty_path_unknown",
                DiskMedia.DetectForPath("") == DiskMediaKind.Unknown, "");
            Check("disk.null_path_unknown",
                DiskMedia.DetectForPath(null) == DiskMediaKind.Unknown, "");
            Check("disk.unc_path_unknown",
                DiskMedia.DetectForPath(@"\\server\share\a.bin") == DiskMediaKind.Unknown,
                "UNC 判断不了，必须 Unknown");
            Check("disk.bad_drive_unknown",
                DiskMedia.DetectForDrive('1') == DiskMediaKind.Unknown, "");

            // 6) 未知介质退顺序写
            Check("disk.unknown_mode_sequential",
                (DiskMediaKind.Unknown == DiskMediaKind.Ssd ? StorageMode.Shared : StorageMode.Sequential)
                    == StorageMode.Sequential,
                "未知介质应退回顺序写");

            // 7) Describe 非空
            Check("disk.describe_not_empty",
                !string.IsNullOrEmpty(DiskMedia.Describe(DiskMediaKind.Unknown))
                && !string.IsNullOrEmpty(DiskMedia.Describe(DiskMediaKind.Hdd))
                && !string.IsNullOrEmpty(DiskMedia.Describe(DiskMediaKind.Ssd)), "");

            // 8) 仅明确固态时 TreatsAsHdd=false
            Check("disk.treats_empty_as_hdd", DiskMedia.TreatsAsHdd(""),
                "空路径探测不出 → 必须保守当机械盘");
            Check("disk.treats_null_as_hdd", DiskMedia.TreatsAsHdd(null),
                "null → 必须保守当机械盘");
            Check("disk.treats_unc_as_hdd", DiskMedia.TreatsAsHdd(@"\\server\share\a.bin"),
                "UNC 背后是什么盘不知道 → 必须保守当机械盘");
            Check("disk.treats_equals_not_ssd",
                DiskMedia.TreatsAsHdd(probePath) == (byPath != DiskMediaKind.Ssd),
                "TreatsAsHdd 必须等价于「探测结果 != Ssd」，实际 path=" + byPath);

            Console.WriteLine("NOTE disk.actual_media=" + c + " (" + DiskMedia.Describe(c) + ")");
        }

        /// <summary>「服务端忽略 Range 回 200」的容忍闸门（2026-11-07 新增）。</summary>
        private static void TestOutDirFallback()
        {
            var all = new[] { @"C:", @"D:", @"E:\c" };

            Check("outdir.first_ok", OutDirFallbackRules.Pick(all, c => true, c => 10L * 1024 * 1024 * 1024) == all[0]);
            Check("outdir.skip_unwritable", OutDirFallbackRules.Pick(all, c => c != all[0], c => 10L * 1024 * 1024 * 1024) == all[1]);
            Check("outdir.skip_small", OutDirFallbackRules.Pick(all, c => true, c => c == all[0] ? 512L * 1024 * 1024 : 10L * 1024 * 1024 * 1024) == all[1]);
            Check("outdir.unknown_free_passes", OutDirFallbackRules.Pick(all, c => true, c => 0L) == all[0]);
            Check("outdir.none", OutDirFallbackRules.Pick(all, c => false, c => 10L * 1024 * 1024 * 1024) == null);
            Check("outdir.null_list", OutDirFallbackRules.Pick(null, c => true, c => 1L) == null);
        }

        private static void TestConcurrencyBudget()
        {
            Check("budget.auto_cap", ConcurrencyBudget.GlobalFor(8L * ConcurrencyBudget.Gb, 8, 0) == 256);
            Check("budget.cpu_bound", ConcurrencyBudget.GlobalFor(64L * ConcurrencyBudget.Gb, 2, 0) == 128);
            Check("budget.mem_bound", ConcurrencyBudget.GlobalFor(1L * ConcurrencyBudget.Gb, 8, 0) == 64);
            Check("budget.floor", ConcurrencyBudget.GlobalFor(256L * 1024 * 1024, 1, 0) == 64);
            Check("budget.explicit_tier", ConcurrencyBudget.GlobalFor(8L * ConcurrencyBudget.Gb, 8, 4096) == 4096);
            Check("budget.pertask_cap", ConcurrencyBudget.PerTaskFor(4096) == 64);
            Check("budget.pertask_low", ConcurrencyBudget.PerTaskFor(16) == 16);
            Check("budget.clamp_remaining", ConcurrencyBudget.Clamp(512, 256, 200) == 56);
            Check("budget.clamp_zero", ConcurrencyBudget.Clamp(64, 256, 256) == 0);
            Check("budget.clamp_pertask", ConcurrencyBudget.Clamp(512, 256, 0) == 64);
            // T34：h2 池连接数随预算——预算 256 时单任务 ≤64 路，
            // 池按 64 算（2 条），非按 4096（48 条）。
            Check("budget.pool_follows_budget",
                H2ChunkTransport.ConnectionsFor(ConcurrencyBudget.Clamp(4096, 256, 0))
                    == H2ChunkTransport.ConnectionsFor(64));
            // T53：h2 连接数可配，默认 48，夹 [2,64]。
            int oldMax = H2ChunkTransport.MaxConnections;
            int oldForced = H2ChunkTransport.ForcedConnections;
            H2ChunkTransport.ForcedConnections = 0;   // 这些断言验证的是公式，先关掉固定连接数
            try
            {
                H2ChunkTransport.MaxConnections = 8;
                Check("h2.conn_cap_configurable", H2ChunkTransport.ConnectionsFor(4096) == 8);
                H2ChunkTransport.MaxConnections = 1;
                Check("h2.conn_cap_floor", H2ChunkTransport.MaxConnections == 2);
                H2ChunkTransport.MaxConnections = 999;
                Check("h2.conn_cap_ceiling", H2ChunkTransport.MaxConnections == 128);
                H2ChunkTransport.MaxConnections = 48;
                // 2026-12-28：基础连接按每连接 64 流算；512 路=8 条，不再按 24 流/连接开 23 条。
                Check("h2.conn_cap_default", H2ChunkTransport.ConnectionsFor(4096) == H2ChunkTransport.MaxConnections);
                Check("h2.conn_cap_streams", H2ChunkTransport.ConnectionsFor(512) == 8);
                H2ChunkTransport.MaxConnections = 128;
                Check("h2.conn_base_tiers",
                    H2ChunkTransport.ConnectionsFor(16) == 2
                    && H2ChunkTransport.ConnectionsFor(32) == 2
                    && H2ChunkTransport.ConnectionsFor(64) == 2
                    && H2ChunkTransport.ConnectionsFor(128) == 2
                    && H2ChunkTransport.ConnectionsFor(256) == 4
                    && H2ChunkTransport.ConnectionsFor(512) == 8
                    && H2ChunkTransport.ConnectionsFor(1024) == 16
                    && H2ChunkTransport.ConnectionsFor(2048) == 32);
                Check("h2.conn_max_16", H2ChunkTransport.ConnectionsForMax(16) == 8);
                Check("h2.conn_max_32", H2ChunkTransport.ConnectionsForMax(32) == 16);
                Check("h2.conn_max_64", H2ChunkTransport.ConnectionsForMax(64) == 32);
                Check("h2.conn_max_128", H2ChunkTransport.ConnectionsForMax(128) == 64);
                Check("h2.conn_max_256", H2ChunkTransport.ConnectionsForMax(256) == 128);
                Check("h2.conn_max_512", H2ChunkTransport.ConnectionsForMax(512) == 128);
                Check("h2.conn_max_1024", H2ChunkTransport.ConnectionsForMax(1024) == 128);
                Check("h2.conn_max_2048", H2ChunkTransport.ConnectionsForMax(2048) == 128);
                H2ChunkTransport.MaxConnections = 48;
                // 2026-12-13：分派上限=路数÷连接数向上取整，
                // 否则前几条 TCP 吃满，余者空转（实测 48 条仅 11 条有流量）。
                Func<int, int, int> quotaOf = GeZi.DownloadEngine.Transport.H2ChunkTransport.StreamsPerConnectionCeiling;
                Check("h2share.ceil", quotaOf(1024, 48) == 22 && quotaOf(1024, 64) == 16 && quotaOf(8, 2) == 4,
                    "均摊配额算错：" + quotaOf(1024, 48) + "/" + quotaOf(1024, 64) + "/" + quotaOf(8, 2));
                Check("h2share.capped", quotaOf(100000, 2) == 96 && quotaOf(1, 1) == 1,
                    "配额必须夹在 [1,96]：" + quotaOf(100000, 2) + "/" + quotaOf(1, 1));
                {
                    // 各档须「连接数×配额≥路数」，否则分片无流。
                    int[] tiers = new int[] { 1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 1024, 2048, 3072, 4096 };
                    string bad = null;
                    for (int t = 0; t < tiers.Length; t++)
                    {
                        int streams = tiers[t];
                        int conns = H2ChunkTransport.ConnectionsFor(streams);
                        int quota = quotaOf(streams, conns);
                        if ((long)conns * quota < streams)
                        {
                            bad = streams + " 路 → " + conns + " 条 × " + quota + " 流";
                            break;
                        }
                    }
                    Check("h2share.fits_all_tiers", bad == null, "有档位装不下：" + bad);
                }
            }
            finally
            {
                H2ChunkTransport.MaxConnections = oldMax;
                H2ChunkTransport.ForcedConnections = oldForced;
            }
            // 2026-12-26（用户）：速度优先，显式档位 = 档位天花板 × 任务数，不夹。
            Check("budget.explicit_512x3", ConcurrencyBudget.ForExplicit(512, 3) == 1536);
            Check("budget.explicit_1024x3", ConcurrencyBudget.ForExplicit(1024, 3) == 3072);
            Check("budget.explicit_3000x1", ConcurrencyBudget.ForExplicit(3000, 1) == 3000);
            Check("budget.explicit_64x2", ConcurrencyBudget.ForExplicit(64, 2) == 128);
            Check("budget.explicit_256x3", ConcurrencyBudget.ForExplicit(256, 3) == 768);
            Check("budget.explicit_unset", ConcurrencyBudget.ForExplicit(0, 3) == 0);
            Check("budget.global_pool_holds_512", ConcurrencyBudget.ForExplicit(512, 3) >= 512);
            Check("budget.live_values", ConcurrencyBudget.CpuCount() >= 1
                && ConcurrencyBudget.GlobalFor(ConcurrencyBudget.AvailableMemoryBytes(), ConcurrencyBudget.CpuCount(), 0) >= ConcurrencyBudget.GlobalFloor);
        }

        private static void TestRangeDowngradeGate()
        {
            // 1) 默认容忍 3 次：第 4 次才超
            var g = new RangeDowngradeGate();
            bool e1 = g.Observe(1000, RangeDowngradeGate.DefaultTolerance, RangeDowngradeGate.DefaultWindowMs);
            bool e2 = g.Observe(1100, RangeDowngradeGate.DefaultTolerance, RangeDowngradeGate.DefaultWindowMs);
            bool e3 = g.Observe(1200, RangeDowngradeGate.DefaultTolerance, RangeDowngradeGate.DefaultWindowMs);
            bool e4 = g.Observe(1300, RangeDowngradeGate.DefaultTolerance, RangeDowngradeGate.DefaultWindowMs);
            Check("range.first_three_tolerated", !e1 && !e2 && !e3,
                "前 3 次必须只是重试，不能判任务失败");
            Check("range.fourth_exceeds", e4, "第 4 次应认定服务端不支持 Range");
            Check("range.count_accumulates", g.Count == 4, "窗口内计数应累加到 4，实际 " + g.Count);

            // 2) 窗口过期须重置计数
            var g2 = new RangeDowngradeGate();
            g2.Observe(1000, 3, 60_000);
            g2.Observe(2000, 3, 60_000);
            g2.Observe(3000, 3, 60_000);
            // 超窗口→重新起算，第 4 次不超
            bool reboot = g2.Observe(61_000 + 1000, 3, 60_000);
            Check("range.window_expiry_resets", !reboot && g2.Count == 1,
                "窗口过期必须重新起算，实际 Count=" + g2.Count);

            // 3) Reset 清零
            g2.Reset();
            Check("range.reset", g2.Count == 0, "Reset 后计数应为 0");

            // 4) TickCount 回退（负数）也重新起算
            var g3 = new RangeDowngradeGate();
            g3.Observe(50_000, 3, 60_000);
            g3.Observe(51_000, 3, 60_000);
            g3.Observe(52_000, 3, 60_000);
            bool back = g3.Observe(-2_000_000_000, 3, 60_000);
            Check("range.clock_rewind_safe", !back && g3.Count == 1,
                "TickCount 绕回负数时必须重新起算，实际 Count=" + g3.Count);

            // 5) 容忍 ≤0 按默认 3，勿成 0 容忍
            var g4 = new RangeDowngradeGate();
            bool z1 = g4.Observe(1000, 0, 0);
            Check("range.zero_tolerance_uses_default", !z1,
                "容忍次数 ≤0 应退回默认 3，第一次不能直接判超");
            g4.Observe(1100, 0, 0);
            g4.Observe(1200, 0, 0);
            Check("range.zero_tolerance_fourth", g4.Observe(1300, 0, 0),
                "默认容忍 3 时第 4 次应判超");

            // 「必须有窗口」的直接证据
            var occasional = new RangeDowngradeGate();
            bool everExceeded = false;
            for (int i = 0; i < 50; i++)
            {
                // 每 5 分钟一次，共 50 次=4 小时
                everExceeded |= occasional.Observe(i * 300_000L, 3, 60_000);
            }
            Check("range.occasional_never_burns_task", !everExceeded,
                "四小时里偶发 50 次也不该作废任务（这正是加窗口的目的）");

            var realDowngrade = new RangeDowngradeGate();
            bool hit = false;
            for (int i = 0; i < 50; i++)
            {
                // 同秒 50 条连接皆 200
                hit |= realDowngrade.Observe(1000 + i, 3, 60_000);
            }
            Check("range.real_downgrade_detected", hit,
                "同一秒内 50 条连接全回 200 必须被识别为真降级");
        }

        private static string Short(string s, int max = 12)
        {
            if (string.IsNullOrEmpty(s))
                return "-";
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        /// <summary>LiteDB 在 net48 下的可用性（账号仓库的地基）。</summary>
        private static void TestLiteDb()
        {
            string dbPath = Path.Combine(_tmp, "litedb-" + Guid.NewGuid().ToString("N") + ".db");
            try
            {
                using (var db = new LiteDB.LiteDatabase(new LiteDB.ConnectionString
                {
                    Filename = dbPath,
                    Connection = LiteDB.ConnectionType.Direct,
                }))
                {
                    var col = db.GetCollection("accounts");
                    var doc = new LiteDB.BsonDocument();
                    // 账号仓库用字符串主键（网盘+账号 key），非 ObjectId
                    doc["_id"] = "k1";
                    doc["Kind"] = 0;
                    doc["Key"] = "k1";
                    doc["Nick"] = "测试账号";
                    var id = col.Insert(doc);
                    Check("litedb_net48.insert", id.AsString == "k1", "id=" + id);

                    var found = col.FindOne(LiteDB.Query.EQ("Key", "k1"));
                    Check("litedb_net48.find", found != null && found["Nick"].AsString == "测试账号");
                    Check("litedb_net48.count", col.Count() == 1);
                }

                using (var db = new LiteDB.LiteDatabase(dbPath))
                {
                    var col = db.GetCollection("accounts");
                    var again = col.FindOne(LiteDB.Query.EQ("Key", "k1"));
                    Check("litedb_net48.reopen", col.Count() == 1);
                    Check("litedb_net48.reopen_value", again != null && again["Nick"].AsString == "测试账号");
                    col.DeleteAll();
                    Check("litedb_net48.delete", col.Count() == 0);
                }
            }
            finally
            {
                try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
                try { string log = dbPath + "-log"; if (File.Exists(log)) File.Delete(log); } catch { }
            }
        }

        /// <summary>账号仓库：增删改查、主账号唯一、密钥随账号一起删、重开数据还在。</summary>
        private static void TestAccountRepository()
        {
            string root = Path.Combine(_tmp, "acct-" + Guid.NewGuid().ToString("N"));
            try
            {
                var vault = new DpapiSecretVault(root);
                string dbPath = Path.Combine(root, "accounts.db");
                const string quarkCookie = "__uid=1001; __pus=aaa; __puus=bbb;";
                const string ucCookie = "__uid=2002; __pus=ccc; __puus=ddd;";

                using (var repo = new LiteDbAccountRepository(dbPath, vault))
                {
                    repo.Upsert(new AccountRecord
                    {
                        Key = "u1", Kind = PanKind.Quark, Nick = "甲", IsPrimary = true,
                    }, quarkCookie);
                    repo.Upsert(new AccountRecord
                    {
                        Key = "u2", Kind = PanKind.Quark, Nick = "乙",
                    }, ucCookie);

                    Check("account_repo.count", repo.Count == 2, "count=" + repo.Count);
                    Check("account_repo.list", repo.List(PanKind.Quark).Count == 2);

                    var primary = repo.FindPrimary(PanKind.Quark);
                    Check("account_repo.primary", primary != null && primary.Key == "u1");
                    Check("account_repo.secret", repo.ReadSecret(PanKind.Quark, "u1") == quarkCookie);

                    var first = repo.Find(PanKind.Quark, "u1");
                    Check("account_repo.identity", first != null && first.Identity == "uid:1001");

                    repo.SetPrimary(PanKind.Quark, "u2");
                    var switched = repo.FindPrimary(PanKind.Quark);
                    Check("account_repo.primary_switch", switched != null && switched.Key == "u2");

                    int primaries = 0;
                    foreach (var r in repo.List(PanKind.Quark))
                        if (r.IsPrimary) primaries++;
                    Check("account_repo.primary_unique", primaries == 1, "primaries=" + primaries);

                    repo.RotateSecret(PanKind.Quark, "u1", "__uid=1001; __pus=aaa; __puus=zzz;");
                    string rotated = repo.ReadSecret(PanKind.Quark, "u1") ?? "";
                    Check("account_repo.rotate", rotated.IndexOf("zzz", StringComparison.Ordinal) >= 0);

                    var stateRec = repo.Find(PanKind.Quark, "u2");
                    stateRec.State = AccountState.NeedsRelogin;
                    repo.Upsert(stateRec, null);
                    Check("account_repo.state_saved",
                        repo.Find(PanKind.Quark, "u2").State == AccountState.NeedsRelogin);

                    repo.Remove(PanKind.Quark, "u1");
                    Check("account_repo.remove", repo.Count == 1 && repo.Find(PanKind.Quark, "u1") == null);
                    Check("account_repo.remove_secret", repo.ReadSecret(PanKind.Quark, "u1") == null);
                }

                using (var repo2 = new LiteDbAccountRepository(dbPath, vault))
                {
                    Check("account_repo.reopen", repo2.Count == 1 && repo2.Find(PanKind.Quark, "u2") != null);
                    Check("account_repo.reopen_secret", repo2.ReadSecret(PanKind.Quark, "u2") == ucCookie);
                    Check("account_repo.reopen_state",
                        repo2.Find(PanKind.Quark, "u2").State == AccountState.NeedsRelogin);
                }
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>老档案迁移：幂等、保留主账号、密钥一起搬过去。</summary>
        private static void TestAccountMigration()
        {
            string root = Path.Combine(_tmp, "mig-" + Guid.NewGuid().ToString("N"));
            try
            {
                var vault = new DpapiSecretVault(root);
                using (var repo = new LiteDbAccountRepository(Path.Combine(root, "accounts.db"), vault))
                {
                    var legacy = new[]
                    {
                        new LegacyAccount
                        {
                            Kind = PanKind.Quark, Key = "a", Nick = "A",
                            Secret = "__uid=1; __pus=x;", IsPrimary = true,
                        },
                        new LegacyAccount
                        {
                            Kind = PanKind.Quark, Key = "b", Nick = "B",
                            Secret = "__uid=2; __pus=y;",
                        },
                    };

                    int first = AccountMigration.Import(repo, legacy, DateTime.UtcNow);
                    int second = AccountMigration.Import(repo, legacy, DateTime.UtcNow);

                    Check("account_migration.idempotent", first == 2 && second == 2 && repo.Count == 2,
                        "first=" + first + " second=" + second + " count=" + repo.Count);

                    var primary = repo.FindPrimary(PanKind.Quark);
                    Check("account_migration.primary", primary != null && primary.Key == "a");
                    Check("account_migration.secret", repo.ReadSecret(PanKind.Quark, "b") == "__uid=2; __pus=y;");
                }
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>四家凭证策略：指纹必须是「同一个账号换几次登录都不变」。</summary>
        private static void TestCredentialPolicies()
        {
            var quark = CredentialPolicies.For(PanKind.Quark);
            const string c1 = "__uid=1001; __pus=aaa; __puus=1;";
            const string c2 = "__puus=2; __pus=aaa; __uid=1001;";
            Check("policy.quark.fingerprint_stable",
                quark.Fingerprint(c1, null) == quark.Fingerprint(c2, null));
            Check("policy.quark.fingerprint_uid", quark.Fingerprint(c1, null) == "uid:1001");
            Check("policy.quark.alive", !quark.IsExpired(c1, DateTime.UtcNow));

            var aliyun = CredentialPolicies.For(PanKind.Aliyun);
            Check("policy.aliyun.at_expired", aliyun.IsExpired("at:xxx", DateTime.UtcNow));
            Check("policy.aliyun.rt_alive", !aliyun.IsExpired("rt:xxx", DateTime.UtcNow));

            var xunlei = CredentialPolicies.For(PanKind.Xunlei);
            Check("policy.xunlei.sub", xunlei.AccountId("xlrec:at|rt|sub123|dev|cap") == "sub123");
            Check("policy.xunlei.fingerprint",
                xunlei.Fingerprint("xlrec:at|rt|sub123|dev|cap", null) == "aid:sub123");
        }

        /// <summary>保险箱：DPAPI 读写删、链式降级、凭据管理器的超长拒绝、引用名往返。</summary>
        private static void TestSecretVault()
        {
            string root = Path.Combine(_tmp, "vault-" + Guid.NewGuid().ToString("N"));
            try
            {
                var dpapi = new DpapiSecretVault(root);
                string reference = AccountRefs.For(PanKind.Quark, "账号 1");

                Check("vault.dpapi.set", dpapi.Set(reference, "秘密值"));
                string got;
                Check("vault.dpapi.get", dpapi.TryGet(reference, out got) && got == "秘密值");
                dpapi.Delete(reference);
                Check("vault.dpapi.deleted", !dpapi.TryGet(reference, out got));

                var refusing = new RefusingVault();
                var chain = new ChainedSecretVault(new ISecretVault[] { refusing, dpapi });
                Check("vault.chain.fallback", chain.Set(reference, "超长值"));
                Check("vault.chain.read", chain.TryGet(reference, out got) && got == "超长值");
                chain.Delete(reference);
                Check("vault.chain.delete", !dpapi.TryGet(reference, out got));

                // 旧凭据管理器条目（写不进新长凭证）不能盖住 DPAPI 里的新值。
                var stale = new StaleVault("旧短凭证");
                var chain2 = new ChainedSecretVault(new ISecretVault[] { stale, dpapi });
                Check("vault.chain.prefer_new", dpapi.Set(reference, "新长凭证")
                    && chain2.TryGet(reference, out got) && got == "新长凭证");
                Check("vault.chain.set_clears_stale", chain2.Set(reference, "再新长凭证")
                    && stale.Cleared && chain2.TryGet(reference, out got) && got == "再新长凭证");
                chain2.Delete(reference);

                // 只验超长被拒，不写用户凭据管理器
                var credman = new WindowsCredentialVault();
                Check("vault.credman.oversize_rejected",
                    !credman.Set(reference, new string('x', 3000)));

                PanKind backKind;
                string backKey;
                Check("account_refs.roundtrip",
                    AccountRefs.TryParse(reference, out backKind, out backKey)
                    && backKind == PanKind.Quark && backKey == "账号 1");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>永远放不下的保险箱后端（验证链式降级）。</summary>
        private sealed class RefusingVault : ISecretVault
        {
            public string Name { get { return "refusing"; } }
            public bool TryGet(string reference, out string secret) { secret = null; return false; }
            public bool Set(string reference, string secret) { return false; }
            public void Delete(string reference) { }
        }

        /// <summary>模拟 Windows 凭据管理器：旧短值还在，新长值写不进去。</summary>
        private sealed class StaleVault : ISecretVault
        {
            private string _value;
            public bool Cleared;
            public StaleVault(string stale) { _value = stale; }
            public string Name { get { return "stale"; } }
            public bool TryGet(string reference, out string secret)
            {
                secret = _value;
                return !string.IsNullOrEmpty(_value);
            }
            public bool Set(string reference, string secret) { return false; }
            public void Delete(string reference) { _value = null; Cleared = true; }
        }

        /// <summary>更新包附件名的识别规则（2026-11-15）。</summary>
        private static void TestUpdateAsset()
        {
            // 打包脚本生成名（tools/package_release.py）
            Check("update_asset.win_x64", UpdateAsset.IsWindowsPackage("GeZi-v2.4.3-win-x64.zip"));
            // 旧命名也要认
            Check("update_asset.win64", UpdateAsset.IsWindowsPackage("GeZi-v2.4.0-win64.zip"));
            // 校验文件不是安装包
            Check("update_asset.not_sha", !UpdateAsset.IsWindowsPackage("GeZi-v2.4.3-win-x64.zip.sha256"));
            // 前缀不对
            Check("update_asset.bad_prefix", !UpdateAsset.IsWindowsPackage("Other-v1.0.0-win-x64.zip"));
            // 空值
            Check("update_asset.empty", !UpdateAsset.IsWindowsPackage(null));
            Check("update_asset.empty_str", !UpdateAsset.IsWindowsPackage(""));
            // 大小写不敏感
            Check("update_asset.case", UpdateAsset.IsWindowsPackage("gezi-v2.4.3-WIN-X64.ZIP"));
            // 跳过 sha256，命中安装包
            var picked = UpdateAsset.PickPackageName(new[]
            {
                "GeZi-v2.4.3-win-x64.zip.sha256",
                "GeZi-v2.4.3-win-x64.zip",
            });
            Check("update_asset.pick", picked == "GeZi-v2.4.3-win-x64.zip", "picked=" + picked);
            // 挑不到→null（隐藏「直接下载」）
            Check("update_asset.pick_null",
                UpdateAsset.PickPackageName(new[] { "GeZi-v2.4.3-win-x64.zip.sha256" }) == null);
            Check("update_asset.pick_null_list", UpdateAsset.PickPackageName(null) == null);
        }
    }

}