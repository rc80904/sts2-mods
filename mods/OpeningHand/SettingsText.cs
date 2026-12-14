namespace OpeningHand;

internal sealed record SettingsText(
    string Title, string AutoSort, string SortHand, string Unbound,
    string ClearBinding, string Hint, string Capture, string Conflict, string SaveError,
    string CostDown, string CostUp, string Duration, string Appearance, string Features, string Shortcuts,
    string ShowInRun, string LateSort, string LateInsert, string DragEntryHint,
    string ShowOnMap, string ShowDuringCombat)
{
    private static readonly SettingsText English = new(
        "Hand Sorting Settings", "Sort hand automatically at turn start", "Sort hand: ",
        "Unbound", "Clear binding", "Press to sort your hand. Press again to restore its previous order if the cards haven't changed.",
        "Press a key or key combination. Esc cancels.", "This key is used by the game. Try another.",
        "Could not save settings.", "Cost decrease color", "Cost increase color", "Flash duration (seconds)",
        "Appearance", "Features", "Hotkeys", "Show settings during a run", "Sort mid-turn draws at the end of the hand",
        "Merge mid-turn draws into sorted groups", "Click to open settings. Drag to move this button.",
        "Show on the map", "Show in combat");

    private static readonly SettingsText SimplifiedChinese = new(
        "手牌整理设置", "回合开始时自动整理手牌", "一键整理：",
        "未绑定", "清除绑定", "战斗中按一次整理手牌。手牌没变时，再按一次恢复原顺序。",
        "按下按键或组合键，Esc 取消。", "该按键已被游戏使用，请换一个。", "无法保存设置。",
        "减费闪烁颜色", "加费闪烁颜色", "闪烁时长（秒）",
        "外观", "功能", "按键", "局内显示设置入口", "回合中抽到的牌在手牌末尾排序", "将回合中抽到的牌插入已分类牌组",
        "单击打开设置，拖动可移动按钮。", "地图上显示", "战斗中显示");

    private static readonly SettingsText TraditionalChinese = new(
        "手牌整理設定", "回合開始時自動整理手牌", "一鍵整理：",
        "未綁定", "清除綁定", "戰鬥中按一次整理手牌。手牌沒變時，再按一次恢復原順序。",
        "按下按鍵或組合鍵，按 Esc 取消。", "此按鍵已被遊戲使用，請改用其他按鍵。", "無法儲存設定。",
        "減費閃爍顏色", "加費閃爍顏色", "閃爍時間（秒）",
        "外觀", "功能", "按鍵", "遊戲中顯示設定入口", "回合中抽到的牌在手牌末尾排序", "將回合中抽到的牌插入已分類牌組",
        "點一下開啟設定，拖曳可移動按鈕。", "在地圖上顯示", "戰鬥中顯示");

    private static readonly SettingsText Japanese = new(
        "手札整理の設定", "ターン開始時に手札を自動整理する", "手札を整理：",
        "未設定", "割り当てを解除", "戦闘中にキーを押すと手札を整理します。手札が変わっていなければ、もう一度押すと元の順番に戻ります。",
        "キーまたはキーの組み合わせを押してください。Esc でキャンセルできます。",
        "このキーはゲームで使用されています。別のキーを選んでください。", "設定を保存できませんでした。",
        "コスト減少時の色", "コスト増加時の色", "点滅時間（秒）",
        "外観", "機能", "キー設定", "プレイ中に設定ボタンを表示する", "ターン中に引いたカードを手札の末尾で整理する",
        "ターン中に引いたカードを整理済みのグループに入れる", "クリックで設定を開き、ドラッグでボタンを移動します。",
        "マップで表示", "戦闘中に表示");

    private static readonly SettingsText Korean = new(
        "손패 정리 설정", "턴 시작 시 손패 자동 정리", "손패 정리: ",
        "미지정", "키 지정 해제", "전투 중 키를 누르면 손패를 정리합니다. 손패가 그대로라면 다시 눌러 이전 순서로 되돌릴 수 있습니다.",
        "키 또는 키 조합을 누르세요. Esc를 누르면 취소됩니다.",
        "게임에서 이미 사용하는 키입니다. 다른 키를 지정하세요.", "설정을 저장하지 못했습니다.",
        "비용 감소 시 색상", "비용 증가 시 색상", "깜빡임 시간(초)",
        "모양", "기능", "단축키", "플레이 중 설정 버튼 표시", "턴 도중 뽑은 카드를 손패 끝에서 정리",
        "턴 도중 뽑은 카드를 정리된 그룹에 합치기", "클릭하면 설정이 열리고, 드래그하면 버튼을 옮길 수 있습니다.",
        "지도에서 표시", "전투 중 표시");

    internal static SettingsText ForLanguage(string? language)
    {
        return language?.Trim().ToLowerInvariant().Replace('_', '-') switch
        {
            "zhs" or "schinese" or "zh" or "zh-cn" or "zh-sg" => SimplifiedChinese,
            "zht" or "tchinese" or "zh-tw" or "zh-hk" or "zh-mo" => TraditionalChinese,
            string code when code.StartsWith("zh-hans", StringComparison.Ordinal) => SimplifiedChinese,
            string code when code.StartsWith("zh-hant", StringComparison.Ordinal) => TraditionalChinese,
            "jpn" or "japanese" or "ja" or "ja-jp" => Japanese,
            "kor" or "koreana" or "ko" or "ko-kr" => Korean,
            _ => English
        };
    }
}
