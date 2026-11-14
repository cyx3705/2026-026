using HistoryAurora.Shell.Components.Pages;

namespace HistoryAurora.Shell.Components.Catalog;

/// <summary>页面节点：<c>PageRenderer</c> 认的每一个 <c>type</c>。新增节点类型必须在这里补一条，否则门禁不过。</summary>
public static partial class ComponentCatalog
{
    private static ComponentField NodeType => new("type", "string", "节点类型，大小写不敏感") { Required = true };

    private static ComponentField NodeId => new("id", "string", "节点在本页内的引用名；表格取数刷新（aurora.ui.refreshdata node=）与选中行引用靠它");

    private static IEnumerable<ComponentSpec> Nodes() =>
    [
        new()
        {
            Name = "barChart", Layer = ComponentLayer.Node, Model = typeof(PageNode),
            Summary = "分组柱状图，跟随主题并占用剩余空间；横轴随数据量滚动",
            Fields = [NodeType, NodeId,
                new("text", "string", "图表标题"),
                new("columns", "column[]", "第一列为分类标签，其余列为非负数值系列；key 取字段，title 为图例"),
                new("dataSource", "object", "只读完整行集，与 table 相同行字典数组"),
                new("dataSource.command", "string", "取数指令") { Required = true },
                new("dataSource.args", "map<string,string>", "固定参数与选择通道引用")],
            Example = """{ "type":"barChart", "columns":[{"key":"date","title":"日期"},{"key":"views","title":"访问量"}], "dataSource":{"command":"demo.rows"} }""",
            Rules = ["保留源行序；空数据明确提示；全零数据保留零基线", "拒绝缺失、负数和非有限数值；失败清空图表并提示", "使用主题令牌，透明底色沿用所在页面背景；不轮询，通过页面刷新重新取数"],
        },
        new()
        {
            Name = "conversationList", Layer = ComponentLayer.Node, Model = typeof(PageNode),
            Summary = "会话卡片列表：头像首字、标题、最近消息、来源、时间与未读徽标；按 id 保留选中",
            Fields = [NodeType, NodeId,
                new("channel", "string", "把选中原始行发布到选择通道；与 table 同一台账"),
                new("dataSource", "object", "只读完整行集，行字段 id/title/last/source/kind/when/unread；id 必须唯一非空"),
                new("dataSource.command", "string", "取数指令") { Required = true },
                new("dataSource.args", "map<string,string>", "固定参数与选择通道占位符，变化时自动重取")],
            Example = """{ "type": "conversationList", "id": "conversations", "channel": "mymodule.conversation" }""",
            Rules = ["掉线清空并提示；完整刷新按 id 保留选中，选中行消失时清空通道", "只接收完整数组或 snapshot；不使用 deltaCommand，不自动选中或标记已读", "自己滚动并占容器剩余高度，外观封在 Aurora 中", "保留头像，标题与摘要两行；来源与单聊/群聊置于时间下方，与未读徽标同行", "遵循数据源行序；首行身份变化时回到顶部露出新会话，当前选择不变"],
        },
        new()
        {
            Name = "chatTimeline", Layer = ComponentLayer.Node, Model = typeof(PageNode),
            Summary = "聊天时间线：会话标题、入站左气泡、出站右气泡与可复制的多行正文；可选逐词释义；阅读历史时不抢滚动",
            Fields = [NodeType, NodeId,
                new("readAction", "string", "可选本地已读动作 id；最新消息成功显示、可见且滚至底部时调用；{readThrough} 取消息行最大 ts_ms，缺时间戳不调用"),
                new("imageSource", "object", "可选图片只读源，返回 {base64:字符串}；凭据由提供方持有，图片不直接请求网络 URL"),
                new("imageSource.command", "string", "已注册的只读图片指令") { Required = true },
                new("imageSource.args", "map<string,string>", "固定参数、选择通道与 {image.path}；行集接受时固定选择快照"),
                new("wordAction", "string", "逐词中文下方的英文单词点击动作；动作参数可引用词项字段 {word}/{lemma}"),
                new("headerActions", "headerAction[]", "标题栏右侧动作按钮"),
                new("headerActions.action", "string", "动作 id，与 popup 二选一"),
                new("headerActions.popup", "node", "嵌入标题栏右侧的 popup 节点；按钮和浮层使用 popup 自身的声明，与 action 二选一"),
                new("headerActions.title", "string", "按钮文字") { Required = true },
                new("headerActions.style", "string", "语义档位，例如 accent / danger / ghost"),
                new("source", "string", "标题选择引用 {selection.<通道>.<列>}；该行 id 标识会话，subtitle 是副标题"),
                new("text", "string", "未选会话时的标题，缺省消息"),
                new("dataSource", "object", "只读完整行集，行字段 id/who/time/text/direction/ts_ms/words；words 是逐词数组或 JSON 数组字符串，每项含 start/end/word/lemma/gloss/state/learned；direction=out 在右，其余在左；ts_ms 为已读时间戳；images 是 JSON 数组字符串 [{name,path}]；attachment_summary 附件摘要、media_hint 原件缺失说明"),
                new("dataSource.command", "string", "取数指令") { Required = true },
                new("dataSource.args", "map<string,string>", "固定参数与选择通道占位符；无法解析时不请求")],
            Example = """{ "type": "chatTimeline", "id": "messages", "text": "消息" }""",
            Rules = ["行 id 唯一非空；只收完整数组或 snapshot，不使用 deltaCommand", "切会话立即清掉旧消息，迟到结果丢弃；失败清空并提示", "默认滚到最新；向上读历史时刷新保留位置，按回到最新继续跟随", "发送另用 panel 的 multiline 文本框与动作按钮，组件不自动发送", "words 按 start/end 与 text 对齐，英文在上、中文释义在对应单词下方；learned=true 保留中文占位但隐藏；点击单词先隐藏中文再执行 wordAction，失败恢复", "headerActions 在标题栏右侧渲染为动作按钮", "气泡直接铺在页面背景上，消息区不套额外圆角底板", "图片保持比例并贴满气泡，气泡尺寸跟随图片；空正文不留文字区域，非空正文作为图片说明保留", "每条最多预览 16 张图片；按可见区域加载，点击放大在页内展示，关闭或 Escape 返回；失败可重试，path 空值表示原件不可用", "图片上限 8 MiB、4000 万像素；缩略图最长边 360、大图 1600；动画显示静态首帧，不支持的编码显示失败提示"],
        },
        new()
        {
            Name = "stack",
            Layer = ComponentLayer.Node,
            Model = typeof(PageNode),
            Summary = "顺序容器：子节点竖排或横排。表格、泳道（及内含它们的容器）自动拿剩余尺寸，其余按内容尺寸",
            Fields =
            [
                NodeType,
                NodeId,
                new("orientation", "string", "排列方向") { Default = "vertical", Values = ["vertical", "horizontal"] },
                new("gap", "string", "子节点间距档位；tight 与 normal 同值（等于页面内边距），只有 none 是 0") { Default = "normal", Values = ["none", "tight", "normal"] },
                new("children", "node[]", "子节点，按声明顺序排"),
                new("fill", "bool", "写在 stack 的**子节点**上：这一格占住剩余尺寸，后面的兄弟被推到末端（竖排即窗口底部）；在 grid 里不起作用") { Default = "false" },
            ],
            Example = """
                { "type": "stack", "gap": "normal", "children": [
                  { "type": "text", "text": "说明", "fill": true },
                  { "type": "text", "text": "贴底的一行", "style": "caption" }
                ] }
                """,
            Rules =
            [
                "页面本身不滚，只有组件内部滚：别在外面再包一层会无限长高的容器，也别给表格写死高度",
                "想把某一行固定到页底，给它前面那一格写 fill: true",
                "fill 只占格，面板和文字仍按内容大小贴前；表格等自带视口的内容才撑满这格。Web 沿用相同规则",
            ],
        },
        new()
        {
            Name = "text",
            Layer = ComponentLayer.Node,
            Model = typeof(PageNode),
            Summary = "一段说明文字，自动换行",
            Fields =
            [
                NodeType,
                new("text", "string", "正文；text 节点里是文字，panel / popup 里是标题或按钮文字") { Required = true },
                new("style", "string", "语义档位，不是样式键；text 用 caption / secondary（缺省正文），popup 用 accent 让开关按钮成主操作") { Values = ["caption", "secondary", "accent"] },
            ],
            Example = """{ "type": "text", "text": "选中左侧一行后再操作", "style": "secondary" }""",
            Rules = ["描述里不接受样式键和颜色，长相由 Aurora 决定"],
        },
        new()
        {
            Name = "table",
            Layer = ComponentLayer.Node,
            Model = typeof(PageNode),
            Summary = "表格：列声明 + 一条只读取数指令；外观（行高、字号、表头、分隔线、选中态）全在组件里",
            Fields =
            [
                NodeType,
                NodeId,
                new("columns", "column[]", "列；整个省掉时按各行键的首次出现顺序推断，标题即键名"),
                new("columns.key", "string", "取值键，对应行数据的字段名") { Required = true },
                new("columns.title", "string", "表头文字"),
                new("columns.width", "string", "列宽**权重**，不是像素：\"150\" 与 \"70\" 两列按 150:70 随页面缩放；\"*\" 相当于 200，不写相当于 120"),
                new("columns.cellEditAction", "string", "行内编辑动作 id（与 cellAction 互斥）；Enter 保存、Escape 还原，失焦不提交；参数取开始编辑时的行快照，同名列为新值；失败还原，刷新不触发保存"),
                new("columns.editableWhen", "string", "可选行字段名，值为 true 才可编辑；省略则整列可编辑；只与 cellEditAction 配套"),
                new("columns.cellAction", "string", "点击本列非空单元格执行的动作 id；参数里的 {列名} 取被点那一行"),
                new("columns.cellStyle", "string", "带 cellAction 的格画成什么：缺省链接（墨色字），单击执行；button 画成行内小按钮，按钮上的字就是格里的值；double 画成普通文字，单击只选中这一行、双击才执行") { Values = ["button", "double"] },
                new("dataSource", "object", "取数：组件按需调这条只读指令，数据不内联进描述"),
                new("dataSource.command", "string", "只读指令名，返回行集（字符串字典数组）或快照/增量载荷（见 table.data）") { Required = true },
                new("dataSource.args", "map<string,string>", "固定参数；值里可写 {selection.<通道>.<列>}，通道一变自动重取，取不到值时不发指令"),
                new("dataSource.deltaCommand", "string", "增量指令；拿到首份快照后改调它并自动追加 since=<revision>"),
                new("dataSource.rowKey", "string", "增量合并用的唯一行键；声明了 deltaCommand 就必须给"),
                new("channel", "string", "把选中行发布到这个选择通道（见 selection）；table / conversationList 能发布"),
                new("rowActions", "rowAction[]", "行操作：一份声明同时给出行内按钮与右键菜单"),
                new("rowActions.action", "string", "动作 id；占位符 {列名} 默认取被点那一行的同名列") { Required = true },
                new("rowActions.title", "string", "按钮与菜单项文字"),
                new("rowActions.style", "string", "语义档位") { Values = ["danger"] },
                new("rowActions.inline", "bool", "是否同时放行内按钮；false 只进右键菜单，行操作多于两三条时用") { Default = "true" },
                new("rowActions.args", "map<string,arg>", "只在要写死值或跨节点取值时用；键是动作里的占位符名"),
                new("rowActions.args.value", "string", "写死的值"),
                new("rowActions.args.from", "string", "跨节点取值：<节点 id>.selected.<列>，取本页那张表当前选中行的某列"),
            ],
            Example = """
                { "type": "table", "id": "items", "channel": "mymodule.item",
                  "dataSource": { "command": "mymodule.ui.data", "args": { "view": "items" } },
                  "columns": [
                    { "key": "name", "title": "名称", "width": "*" },
                    { "key": "state", "title": "状态", "width": "80", "cellAction": "mymodule.item.toggle", "cellStyle": "button" }
                  ],
                  "rowActions": [
                    { "action": "mymodule.item.pin", "title": "固定" },
                    { "action": "mymodule.item.drop", "title": "移除", "style": "danger", "inline": false }
                  ] }
                """,
            Rules =
            [
                "行是字符串字典的数组；某行缺的键自动补空串。行数与列数永远由数据决定",
                "取数走宿主安静通道：不回显控制台、不入历史；失败记控制台 Warn，旧内容保留",
                "表格永远铺满可用宽度，不长横向滚动条；最后一列吸收拖动差额",
                "大表按视口挂载行，完整行集、选择与取数版本不裁剪；Web 支持上下、首尾、翻页键，编辑或持有焦点的行不会因滚出视口而丢失",
                "写了 id 的表，用户拖出的列序与列宽比例按 模块/页面/id 记住、跨重启保留；声明的 width 只是初值。没写 id 的表不记",
                "动作解析不到时表照画，上方列出断链原因；行内按钮列宽由 Aurora 估算，不接受声明",
                "Web 行操作与可点击单元格执行期间四周显示主题金色光晕并禁止重复触发；重建行保留运行态，完成或失败后恢复",
                "行操作标题缺省取动作标题，style=danger 与动作 danger 任一成立即为危险样式；跨表 args.from 的节点名和 selected 不区分大小写，列键区分大小写",
                "Web 动作重载原位更新表格操作与断链提示，保留数据、选择、列布局和仍有效的编辑草稿；编辑动作失效取消草稿，不提交，迟到回执不覆盖重绑后的格",
                "不要自己拼 ListView / GridView / DataGrid",
            ],
        },
        new()
        {
            Name = "panel",
            Layer = ComponentLayer.Node,
            Model = typeof(PageNode),
            Summary = "控制面板：一组按行排的小组件（文字、文本框、按钮、开关、来源选择），按钮只绑动作 id",
            Fields =
            [
                NodeType,
                new("id", "string", "面板 id；aurora.ui.panelset panel= 与动作占位符的作用域都认它"),
                new("text", "string", "面板标题") { Default = "面板" },
                new("rows", "row[]", "面板的行，自上而下；行是声明出来的，不是排版算出来的") { Required = true },
                new("rows.mode", "string", "余量怎么分：flex 除一个可变元素外都停在最窄宽度、余量全给它；even 按最窄宽度等比放大") { Default = "flex", Values = ["flex", "even"] },
                new("rows.widgets", "widget[]", "本行的小组件，种类见 panel.* 各条") { Required = true },
            ],
            Example = """
                { "type": "panel", "id": "release", "text": "发布", "rows": [
                  { "widgets": [ { "kind": "textbox", "id": "note", "label": "说明", "flex": true },
                                 { "kind": "button", "action": "mymodule.publish", "text": "发布" } ] },
                  { "mode": "even", "widgets": [ { "kind": "switch", "id": "dry", "label": "只演练", "value": "true", "commitAction": "mymodule.dry" } ] }
                ] }
                """,
            Rules =
            [
                "放得下就不换行，放不下才折行；折出来的仍是同一行，行间横线不会多一条",
                "Web 动作按钮与布尔开关按完整单行内容和 minWidth 的较大值排版，空间不足整控件折行；单控件超过整行才单行省略并在提示中保留全文",
                "一行里两个 flex 只认第一个；一个都没写时可变的是最右边那个",
                "声明里任何一处不合规，整份面板跳过并记错误——半个面板比没有面板更危险",
                "动作失败后解除运行态，在面板内显示失败原因并允许重试；同一动作重试时清除上次失败提示",
                "小型交互控件只能放在 panel / popup 里，页面这一层没有 button / input / select 节点",
                "动作声明刷新后必须重新判断按钮落点、缺省文字、提示与危险档，不能只更新动作台账",
                "panelset 的面板和控件 id 忽略大小写；同 id 的已挂载面板全部回写，某一处没有该控件不影响其他可写副本；程序回写不触发提交",
            ],
        },
        new()
        {
            Name = "popup",
            Layer = ComponentLayer.Node,
            Model = typeof(PageNode),
            Summary = "弹出层：低频内容不占版面，可放面板或完整组件树，点别处收起",
            Fields =
            [
                NodeType,
                new("id", "string", "弹出层 id，可由 aurora.ui.popup 打开或关闭；rows 模式同时作为面板 id"),
                new("text", "string", "开关按钮文字") { Default = "更多" },
                new("rows", "row[]", "与 panel 完全相同的行声明；与 content 二选一"),
                new("content", "node", "完整组件树，可含表格、面板等；不注册独立页面，与 rows 二选一"),
                new("trigger", "string", "怎么打开：button 自带一个按钮；context 不占版面、右键页面空白处唤起") { Default = "button", Values = ["button", "context"] },
            ],
            Example = """
                { "type": "popup", "text": "收录策略", "rows": [
                  { "widgets": [ { "kind": "textbox", "id": "depth", "label": "深度", "value": "2" } ] },
                  { "mode": "even", "widgets": [ { "kind": "button", "action": "mymodule.policy.save", "text": "保存" } ] }
                ] }
                """,
            Rules =
            [
                "context 接的是整页，写在树的哪个位置都一样；同一页最多接一个，第二个渲染成说明原因的牌子",
                "右键落在表格行上是行菜单，落在空白处才是 context 弹出层，两者不冲突",
                "context 看不见是它的代价：只用于页面上本来就有别的东西可看的低频编辑器",
                "Web 电脑端在按钮或指针旁展开，点外部或 Escape 收起；手机进入全屏弹层，Back / 返回收起。草稿保留，菜单归本弹层所在窗口",
            ],
        },
        new()
        {
            Name = "swimlane",
            Layer = ComponentLayer.Node,
            Model = typeof(PageNode),
            Summary = "泳道图：只描述节点与父子关系，排布、连线、颜色、尺寸全由 Aurora 决定",
            Fields =
            [
                NodeType,
                NodeId,
                new("dataSource", "object", "取数指令，返回泳道载荷（见 swimlane.data）；字段与表格的 dataSource 相同") { Required = true },
            ],
            Example = """{ "type": "swimlane", "id": "graph", "dataSource": { "command": "mymodule.ui.data", "args": { "view": "graph" } } }""",
            Rules = ["不显示滚动条，拖拽平移、滚轮导航；默认停在分支头"],
        },
        new()
        {
            Name = "grid",
            Layer = ComponentLayer.Node,
            Model = typeof(PageNode),
            Summary = "响应式栅格：只声明一列至少多宽，列数由可用宽度算出，窄了自动收列",
            Fields =
            [
                NodeType,
                NodeId,
                new("min", "number", "一列的下限宽度（像素）；列数不接受声明"),
                new("gap", "string", "间距档位，同 stack") { Default = "normal", Values = ["none", "tight", "normal"] },
                new("children", "node[]", "子节点"),
            ],
            Example = """{ "type": "grid", "min": 240, "children": [ { "type": "text", "text": "a" }, { "type": "text", "text": "b" } ] }""",
            Rules = ["里面放表格时那一格照样拿到剩余高度，窄屏换行后仍可滚动"],
        },
        new()
        {
            Name = "switch",
            Layer = ComponentLayer.Node,
            Model = typeof(PageNode),
            Summary = "切换容器：一块版面上轮换显示一批组件（几个子页收进一页）；按通道值切，或不写 source 自带一行页签",
            Fields =
            [
                NodeType,
                NodeId,
                new("source", "string", "按哪个值决定显示哪一支，写法 {selection.<通道>.<列>}；通常指向面板里声明了 channel 的选项框（列名固定 value）。不写则自带页签，人点页签切换"),
                new("children", "node[]", "各分支") { Required = true },
                new("case", "string", "写在 switch 的**子节点**上：本支对应 source 的哪个取值，大小写不敏感；第二支起必须写。自带页签时就是页签名，每支都要写"),
            ],
            Example = """
                { "type": "switch", "id": "sections", "source": "{selection.mymodule.section.value}", "children": [
                  { "type": "text", "case": "规则", "text": "规则表" },
                  { "type": "text", "case": "历史", "text": "历史表" }
                ] }
                """,
            Rules =
            [
                "没有任何一支匹配（含通道还没有值）时显示第一支",
                "自带页签：页签行在上、内容在下，开页停在第一页；页签外观封在 Aurora 中",
                "没被切到过的分支不取数；切走再切回是同一个实例，滚动、筛选、选中都还在",
                "source 写坏、没有分支渲染成说明原因的牌子；case 重复、漏写记 Warn。它们不算缺件",
            ],
        },
    ];
}
