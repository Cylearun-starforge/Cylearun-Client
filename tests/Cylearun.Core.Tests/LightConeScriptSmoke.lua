-- Optional FA2 script check from the repository root with Lua 5.1+.
-- Pass an alternate script path when a Lua runtime cannot open a UTF-8 filename.
local intel = {}
local choices, answer, confirmation, moved, message = {}, "", 1, nil, ""
local brush = false
function get_string(section, key, default)
    if section == "Map" and key == "Size" then return "0,0,60,60" end
    if section == "CylearunIntel" then return intel[key] or default end
    return default
end
function write_string(section, key, value)
    assert(section == "CylearunIntel" and type(value) == "string")
    intel[key] = value
end
function delete_key(section, key)
    assert(section == "CylearunIntel")
    intel[key] = nil
end
function running_lua_brush() return brush end
function in_map(x, y) return x == 52 and y == 97 end
function move_to(x,y) moved = {x,y} end
function input_box(text) return answer end
function message_box(text, title, style) message = text; return confirmation end
select_box = {}
function select_box:new(title)
    local values = {}
    function values:add_option(value) table.insert(self, value) end
    function values:do_modal()
        local selected = table.remove(choices, 1)
        for i, value in ipairs(self) do if value:find(selected, 1, true) then return value end end
        error("Choice missing: "..tostring(selected))
    end
    return values
end
local script = assert(loadfile(arg and arg[1] or "tools/Cylearun.MapEditor/LightCone/Scripts/【虚幻】战场情报.lua"))
choices, answer = {"地图作者"}, "海风"
script()
assert(intel.Version == "1" and intel.Author == "海风")
choices, answer = {"战术说明"}, "守住桥头。"
script()
assert(intel.Briefing == "守住桥头。")
brush, X, Y, answer = true, 52, 97, "西岸,桥头"
script()
assert(intel.Point1 == "52,97,西岸,桥头")
holding_click, answer = true, "不生效"
script()
assert(intel.Point1 == "52,97,西岸,桥头")
holding_click, answer = false, string.rep("长",25)
script()
assert(intel.Point1 == "52,97,西岸,桥头")
answer, confirmation = "改名", 2
script()
assert(intel.Point1 == "52,97,西岸,桥头")
confirmation = 1
script()
assert(intel.Point1 == "52,97,改名" and not intel.Point2)
brush, choices = false, {"定位标记","改名"}
script()
assert(moved[1] == 52 and moved[2] == 97)
choices = {"删除标记","改名"}
script()
assert(not intel.Point1)
choices, answer = {"地图作者"}, "取消;破坏"
script()
assert(intel.Author == "海风")
-- The stock FAData.ini checker uses the vanilla 128-byte limit. Include CRLF.
local author = string.rep("编", 48)
local briefing = string.rep("战", 35) .. "守 A" .. string.rep("桥", 562)
choices, answer = {"地图作者"}, author
script()
choices, answer = {"战术说明"}, briefing
script()
for key, value in pairs(intel) do
    assert(#(key .. "=" .. value .. "\r\n") < 128, "Long map line: " .. key)
end
assert(intel.AuthorParts == "2" and intel.Author1 == "|" .. string.rep("编", 36) .. "|")
assert(intel.Briefing1 == "|" .. string.rep("战", 35) .. "守|")
choices = {"查看情报"}
script()
assert(message:find(author, 1, true) and message:find(briefing, 1, true))
choices, answer = {"地图作者"}, "海风"
script()
choices = {"清除说明"}
script()
assert(intel.Author == "海风" and not intel.Briefing)
for key in pairs(intel) do assert(key == "Version" or key == "Author", "Stale map key: "..key) end
-- A corrupted count must not mask the author's next edit on reload.
intel.BriefingParts = "99999"
choices, answer = {"战术说明"}, "守卫东侧。"
script()
assert(intel.Briefing == "守卫东侧。" and not intel.BriefingParts)
intel.Version = "2"
answer = "不适用"
script()
assert(intel.Version == "2" and intel.Author == "海风")
print("Brush, edit, confirmation and isolation checks passed.")
