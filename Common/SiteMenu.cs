namespace MyAsset.Common
{
    // 사이트 전체 메뉴 정의 (2026-10-11 UX 통일).
    // 서랍 메뉴(_SiteNav)와 섹션 탭(_SectionTabs)이 이 한 곳의 정의를 같이 쓴다.
    // 화면 주소·기능은 바꾸지 않고, 비슷한 화면을 한 "섹션"으로 묶어 탭으로 오가게 한다.

    public sealed class SiteMenuItem
    {
        public string Label { get; init; } = "";
        public string Controller { get; init; } = "";
        public string Action { get; init; } = "Index";
        public string? Sub { get; init; }               // 서랍 메뉴에 작게 보이는 설명
        public bool Tab { get; init; } = true;          // 섹션 탭 줄에 보일지
        public bool AnyAction { get; init; }            // 이 컨트롤러의 모든 화면에서 켜짐
        public string[] Also { get; init; } = Array.Empty<string>(); // 같이 켜지는 다른 액션

        public bool Matches(string controller, string action)
        {
            if (!string.Equals(Controller, controller, StringComparison.OrdinalIgnoreCase)) return false;
            if (AnyAction) return true;
            if (string.Equals(Action, action, StringComparison.OrdinalIgnoreCase)) return true;
            return Also.Any(a => string.Equals(a, action, StringComparison.OrdinalIgnoreCase));
        }
    }

    public sealed class SiteMenuGroup
    {
        public string Key { get; init; } = "";
        public string Label { get; init; } = "";
        public string[] Controllers { get; init; } = Array.Empty<string>();
        public SiteMenuItem[] Items { get; init; } = Array.Empty<SiteMenuItem>();

        public bool Owns(string controller) =>
            Controllers.Any(c => string.Equals(c, controller, StringComparison.OrdinalIgnoreCase));

        public SiteMenuItem? Current(string controller, string action) =>
            Items.FirstOrDefault(i => i.Matches(controller, action));
    }

    public static class SiteMenu
    {
        // 일하는 순서대로: ①복기 → ②추천 → ③검토 → ④결정 → ⑤기록 (2026-01 InvestLoop)
        public static readonly SiteMenuGroup[] Groups =
        {
            new SiteMenuGroup
            {
                Key = "home", Label = "홈", Controllers = new[] { "Home" },
                Items = new[]
                {
                    new SiteMenuItem { Label = "이번 주 흐름", Controller = "Home", Action = "Index" },
                }
            },
            new SiteMenuGroup
            {
                Key = "review", Label = "① 복기", Controllers = new[] { "Reports" },
                Items = new[]
                {
                    new SiteMenuItem { Label = "복기 리포트", Controller = "Reports", Action = "Reviews" },
                    new SiteMenuItem { Label = "실수·실패노트", Controller = "Reports", Action = "Notes" },
                }
            },
            new SiteMenuGroup
            {
                Key = "pick", Label = "② 추천", Controllers = new[] { "TradeJournal" },
                Items = new[]
                {
                    new SiteMenuItem { Label = "추천·관찰 목록", Controller = "TradeJournal", Action = "Watchlist", Also = new[] { "WatchlistPreview" } },
                }
            },
            new SiteMenuGroup
            {
                Key = "check", Label = "③ 검토", Controllers = new[] { "Reports" },
                Items = new[]
                {
                    new SiteMenuItem { Label = "매매 계획·위험 심사", Controller = "Reports", Action = "Plans" },
                }
            },
            new SiteMenuGroup
            {
                Key = "decide", Label = "④ 결정", Controllers = new[] { "TradeJournal" },
                Items = new[]
                {
                    new SiteMenuItem { Label = "손절·비중 점검", Controller = "TradeJournal", Action = "Index" },
                }
            },
            new SiteMenuGroup
            {
                Key = "record", Label = "⑤ 기록", Controllers = new[] { "TradeJournal" },
                Items = new[]
                {
                    new SiteMenuItem { Label = "체결 입력", Controller = "TradeJournal", Action = "Create" },
                    new SiteMenuItem { Label = "체결 장부", Controller = "TradeJournal", Action = "Ledger", Also = new[] { "Edit" } },
                    new SiteMenuItem { Label = "보유 종목", Controller = "TradeJournal", Action = "Portfolio" },
                    new SiteMenuItem { Label = "포지션", Controller = "TradeJournal", Action = "Positions", Also = new[] { "Position", "EditPlan" } },
                }
            },
            new SiteMenuGroup
            {
                Key = "ref", Label = "참고", Controllers = new[] { "Reports", "StockCodes" },
                Items = new[]
                {
                    new SiteMenuItem { Label = "리포트 전체", Controller = "Reports", Action = "Index", Also = new[] { "Show" } },
                    new SiteMenuItem { Label = "투자 원칙", Controller = "Reports", Action = "Principles" },
                    new SiteMenuItem { Label = "종목 코드 업로드", Controller = "StockCodes", Action = "Index" },
                }
            },
        };

        // 같은 컨트롤러가 여러 단계에 있으므로 화면(action)까지 보고 고른다
        public static SiteMenuGroup? FindGroup(string controller, string action = "Index") =>
            Groups.FirstOrDefault(g => g.Current(controller, action) != null)
            ?? Groups.FirstOrDefault(g => g.Owns(controller));
    }
}
