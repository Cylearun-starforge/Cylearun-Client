-- 光锥地编 2.11.0 | Ctrl+Alt+S → 执行文件
-- “执行”编辑作者和说明，“脚本刷”点击单元格添加或改名。由制图者决定何时保存地图。
local section, title = "CylearunIntel", "虚幻 · 战场情报"
local function part_count(key)
    if key ~= "Author" and key ~= "Briefing" then return 0 end
    local raw = get_string(section, key .. "Parts", "")
    if raw == "" then return 0 end
    local count = tonumber(raw)
    if count and count >= 1 and count <= 18 and count % 1 == 0 then return count end
    return nil
end

local function read(key)
    local count = part_count(key)
    if not count then return "" end
    if count == 0 then return get_string(section, key, "") end
    local parts = {}
    for i = 1, count do
        local part = get_string(section, key .. i, "")
        if #part > 110 or not part:match("^|.+|$") then return "" end
        parts[i] = part:sub(2, -2)
    end
    return table.concat(parts)
end

local function tell(text)
    message_box(text, title, 0)
end

if running_lua_brush() and holding_click then return end
if get_string("Map", "Size", "") == "" then
    tell("请先打开一张地图。")
    return
end
local version = read("Version")
if version ~= "" and version ~= "1" then
    tell("这张地图使用了其他版本的战场情报，请先更新脚本。")
    return
end

-- 光锥默认检查 128 字节的 INI 行长。按完整 UTF-8 字符分段，两端加 | 保留段间空格。
local function write_parts(key, value)
    local count, start = 0, 1
    for pos, char in value:gmatch("()([^\128-\191][\128-\191]*)") do
        if pos - start + #char > 108 then
            count = count + 1
            write_string(section, key .. count, "|" .. value:sub(start, pos - 1) .. "|")
            start = pos
        end
    end
    write_string(section, key .. (count + 1), "|" .. value:sub(start) .. "|")
    write_string(section, key .. "Parts", tostring(count + 1))
end

local function change(key, value, question)
    if message_box(question .. "\n\n本次只改当前地图中的情报。保存地图后，联机双方都需要使用新版地图。", title, 10) ~= 1 then
        return
    end
    local count = part_count(key) or 18
    if count > 0 then
        delete_key(section, key .. "Parts")
        for i = 1, count do delete_key(section, key .. i) end
    end
    if value and version == "" then write_string(section, "Version", "1") end
    if value and #value > 108 then
        delete_key(section, key)
        write_parts(key, value)
    elseif value then
        write_string(section, key, value)
    else
        delete_key(section, key)
    end
    print("战场情报已修改。请在地编保存地图。若地图旁有同名 .intel.toml，客户端优先读取该文件。")
end

local function ask(prompt, limit)
    local text = input_box(prompt .. "（最多 " .. limit .. " 字，留空取消）")
    if not text then return end
    text = text:match("^%s*(.-)%s*$")
    if text == "" then return end
    -- Count UTF-16 units for the same limits as the launcher. The console uses UTF-8.
    local _, continuation = text:gsub("[\128-\191]", "")
    local _, pairs = text:gsub("[\240-\244]", "")
    if #text - continuation + pairs > limit or text:find("[%c;%[%]]") then
        tell("请控制在 " .. limit .. " 字以内，使用单行文字，避开英文分号和方括号。")
        return
    end
    return text
end

local function point(i)
    local key = "Point" .. i
    local raw = read(key)
    local x, y, label = raw:match("^(%d+),(%d+),(.+)$")
    return key, raw, tonumber(x), tonumber(y), label
end

if running_lua_brush() then
    if not in_map(X, Y) then return end
    local free, existing, old
    for i = 1, 24 do
        local key, raw, x, y, label = point(i)
        if raw == "" and not free then free = key end
        if x == X and y == Y then existing, old = key, label end
    end
    if not existing and not free then
        tell("已有 24 个标记。请点“执行”删除不需要的标记。")
        return
    end
    local pos = tostring(X) .. "," .. tostring(Y)
    local name = ask(old and ("重命名「" .. old .. "」") or ("标记 " .. pos), 24)
    if name then change(existing or free, pos .. "," .. name, "在 " .. pos .. " 标注「" .. name .. "」？") end
    return
end

local menu = select_box:new("战场情报 · 要在地图上添加标记，请用“脚本刷”点击单元格。")
for _, option in ipairs({"查看情报", "填写地图作者", "编写战术说明", "定位标记", "删除标记", "清除作者", "清除说明"}) do
    menu:add_option(option)
end
local action = menu:do_modal()
if action == "查看情报" then
    local list = {"地图作者　" .. read("Author"), "战术说明　" .. read("Briefing")}
    for i = 1, 24 do
        local _, _, x, y, label = point(i)
        if label then table.insert(list, label .. "  (" .. x .. ", " .. y .. ")") end
    end
    tell(table.concat(list, "\n"))
elseif action == "填写地图作者" or action == "编写战术说明" then
    local author = action == "填写地图作者"
    local key = author and "Author" or "Briefing"
    local value = ask(action .. "\n原文　" .. read(key) .. "\n", author and 48 or 600)
    if value then change(key, value, "确认写入以下内容？\n" .. value) end
elseif action == "清除作者" or action == "清除说明" then
    local key = action == "清除作者" and "Author" or "Briefing"
    if read(key) ~= "" then change(key, nil, "确认" .. action .. "？\n" .. read(key)) end
elseif action == "定位标记" or action == "删除标记" then
    local menu = select_box:new(action)
    local items = {}
    for i = 1, 24 do
        local key, _, x, y, label = point(i)
        if label then
            local name = i .. "  " .. label .. "  (" .. x .. ", " .. y .. ")"
            menu:add_option(name)
            items[name] = {key = key, x = x, y = y}
        end
    end
    if not next(items) then
        tell("还没有标记。请用“脚本刷”点击地图。")
        return
    end
    local name = menu:do_modal()
    local choice = items[name]
    if not choice then return end
    if action == "删除标记" then
        change(choice.key, nil, "确认删除标记？\n" .. name)
    elseif choice.x <= 512 and choice.y <= 512 and in_map(choice.x, choice.y) then
        move_to(choice.x, choice.y)
    else
        tell("标记已超出地图范围，建议删除后重新放置。")
    end
end
