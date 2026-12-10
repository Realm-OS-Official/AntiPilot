using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AntiPilot.Services;

namespace AntiPilot.Mcp;

public static class McpServer
{
    private static readonly Dictionary<string, string> ToolToPipeAction = new(StringComparer.Ordinal)
    {
        ["pc_screenshot"] = "screenshot",
        ["pc_get_state"] = "get_state",
        ["pc_mouse_move"] = "mouse_move",
        ["pc_mouse_click"] = "mouse_click",
        ["pc_mouse_down"] = "mouse_down",
        ["pc_mouse_up"] = "mouse_up",
        ["pc_mouse_drag"] = "mouse_drag",
        ["pc_mouse_scroll"] = "mouse_scroll",
        ["pc_type_text"] = "type_text",
        ["pc_key_press"] = "key_press",
        ["pc_hotkey"] = "hotkey",
        ["pc_list_windows"] = "list_windows",
        ["pc_focus_window"] = "focus_window",
        ["pc_wait"] = "wait"
    };

    public static int Run()
    {
        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();
        using var reader = new StreamReader(stdin, new UTF8Encoding(false));
        using var writer = new StreamWriter(stdout, new UTF8Encoding(false)) { AutoFlush = true };

        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            JsonNode? msg;
            try
            {
                msg = JsonNode.Parse(line);
            }
            catch (Exception ex)
            {
                WriteJson(writer, MakeError(null, -32700, $"Parse error: {ex.Message}"));
                continue;
            }

            if (msg is not JsonObject obj)
                continue;

            JsonNode? id = obj["id"]?.DeepClone();
            string? method = obj["method"]?.GetValue<string>();
            if (string.IsNullOrEmpty(method))
                continue;

            // Notifications have no id; never send a JSON-RPC response for them.
            if (id is null)
                continue;

            JsonNode response = HandleRequest(id, method, obj["params"]);
            WriteJson(writer, response);
        }

        return 0;
    }

    private static JsonNode HandleRequest(JsonNode id, string method, JsonNode? @params)
    {
        try
        {
            switch (method)
            {
                case "initialize":
                {
                    string requestedVersion = @params?["protocolVersion"]?.GetValue<string>() ?? "2024-11-05";
                    string negotiated = requestedVersion is "2024-11-05" or "2025-03-26" or "2025-06-18"
                        ? requestedVersion
                        : "2024-11-05";

                    return MakeResult(id, new JsonObject
                    {
                        ["protocolVersion"] = negotiated,
                        ["capabilities"] = new JsonObject
                        {
                            ["tools"] = new JsonObject { ["listChanged"] = false }
                        },
                        ["serverInfo"] = new JsonObject
                        {
                            ["name"] = "antipilot",
                            ["version"] = InstallManager.AppVersion
                        }
                    });
                }

                case "ping":
                    return MakeResult(id, new JsonObject());

                case "tools/list":
                    return MakeResult(id, new JsonObject
                    {
                        ["tools"] = BuildToolDefinitions()
                    });

                case "tools/call":
                {
                    string? toolName = @params?["name"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(toolName) || !ToolToPipeAction.TryGetValue(toolName, out string? pipeAction))
                    {
                        return MakeError(id, -32602, $"Unknown tool '{toolName}'.");
                    }

                    JsonNode? argsNode = @params?["arguments"];
                    object argsObj = argsNode is not null
                        ? JsonSerializer.Deserialize<JsonElement>(argsNode.ToJsonString())
                        : new { };

                    var pipeResp = PipeClient.SendOrAutoLaunch(pipeAction, argsObj);
                    if (!pipeResp.Ok)
                    {
                        var errContent = new JsonArray
                        {
                            new JsonObject
                            {
                                ["type"] = "text",
                                ["text"] = pipeResp.Error ?? "Unknown error from AntiPilot."
                            }
                        };
                        if (pipeResp.Data.HasValue)
                        {
                            errContent.Add(new JsonObject
                            {
                                ["type"] = "text",
                                ["text"] = JsonSerializer.Serialize(pipeResp.Data.Value)
                            });
                        }

                        return MakeResult(id, new JsonObject
                        {
                            ["isError"] = true,
                            ["content"] = errContent
                        });
                    }

                    var content = new JsonArray();
                    if (!string.IsNullOrEmpty(pipeResp.ImageBase64))
                    {
                        content.Add(new JsonObject
                        {
                            ["type"] = "image",
                            ["data"] = pipeResp.ImageBase64,
                            ["mimeType"] = "image/png"
                        });
                    }

                    string textPayload = pipeResp.Data.HasValue
                        ? JsonSerializer.Serialize(pipeResp.Data.Value)
                        : (pipeResp.Message ?? "ok");

                    content.Add(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = textPayload
                    });

                    return MakeResult(id, new JsonObject
                    {
                        ["isError"] = false,
                        ["content"] = content
                    });
                }

                default:
                    return MakeError(id, -32601, $"Method not found: {method}");
            }
        }
        catch (Exception ex)
        {
            return MakeError(id, -32603, ex.Message);
        }
    }

    private static JsonArray BuildToolDefinitions()
    {
        return new JsonArray
        {
            Tool("pc_screenshot",
                "Capture a screenshot of the Windows desktop, a monitor, a region, or the active window. Returns PNG image + pixel coordinates and cursor position.",
                Obj(new()
                {
                    ["target"] = Prop("string", "Capture target: primary (default), virtual (all monitors), monitor, region, or active_window."),
                    ["monitorIndex"] = Prop("integer", "Monitor index (0-based) when target is 'monitor'."),
                    ["x"] = Prop("integer", "Region left coordinate in virtual screen pixels when target is 'region'."),
                    ["y"] = Prop("integer", "Region top coordinate in virtual screen pixels when target is 'region'."),
                    ["width"] = Prop("integer", "Region width in pixels when target is 'region'."),
                    ["height"] = Prop("integer", "Region height in pixels when target is 'region'."),
                    ["drawCursor"] = Prop("boolean", "Overlay a red crosshair at current cursor position (default true)."),
                    ["drawGrid"] = Prop("boolean", "Overlay a 200px coordinate grid with pixel labels (default false).")
                })),

            Tool("pc_get_state",
                "Get current AntiPilot safety state (Armed/Paused/Stopped), cursor coordinates, virtual screen bounds, monitors with DPI scale, and foreground window.",
                Obj(new())),

            Tool("pc_mouse_move",
                "Move the mouse cursor to absolute screen pixel coordinates (x, y).",
                Obj(new()
                {
                    ["x"] = Prop("integer", "Target X coordinate in screen pixels."),
                    ["y"] = Prop("integer", "Target Y coordinate in screen pixels."),
                    ["smooth"] = Prop("boolean", "Smoothly glide cursor to target (default true)."),
                    ["durationMs"] = Prop("integer", "Animation duration in ms when smooth is true (default 120).")
                }, "x", "y")),

            Tool("pc_mouse_click",
                "Click a mouse button at optional (x, y) coordinates or at the current cursor position.",
                Obj(new()
                {
                    ["x"] = Prop("integer", "Optional X coordinate to move to before clicking."),
                    ["y"] = Prop("integer", "Optional Y coordinate to move to before clicking."),
                    ["button"] = Prop("string", "Mouse button: left (default), right, middle, x1, or x2."),
                    ["clicks"] = Prop("integer", "Number of clicks: 1 (default), 2 (double-click), or 3."),
                    ["modifiers"] = ArrayProp("Optional modifier keys held during click, e.g. [\"ctrl\"] or [\"shift\"]."),
                    ["smooth"] = Prop("boolean", "Smoothly move cursor if x, y are provided (default true).")
                })),

            Tool("pc_mouse_down",
                "Press and hold a mouse button at optional (x, y) coordinates.",
                Obj(new()
                {
                    ["button"] = Prop("string", "Mouse button: left (default), right, or middle."),
                    ["x"] = Prop("integer", "Optional X coordinate."),
                    ["y"] = Prop("integer", "Optional Y coordinate.")
                })),

            Tool("pc_mouse_up",
                "Release a previously held mouse button at optional (x, y) coordinates.",
                Obj(new()
                {
                    ["button"] = Prop("string", "Mouse button: left (default), right, or middle."),
                    ["x"] = Prop("integer", "Optional X coordinate."),
                    ["y"] = Prop("integer", "Optional Y coordinate.")
                })),

            Tool("pc_mouse_drag",
                "Press mouse button at (fromX, fromY), drag smoothly to (toX, toY), and release.",
                Obj(new()
                {
                    ["fromX"] = Prop("integer", "Start X coordinate."),
                    ["fromY"] = Prop("integer", "Start Y coordinate."),
                    ["toX"] = Prop("integer", "Destination X coordinate."),
                    ["toY"] = Prop("integer", "Destination Y coordinate."),
                    ["button"] = Prop("string", "Mouse button: left (default) or right."),
                    ["durationMs"] = Prop("integer", "Drag duration in ms (default 260).")
                }, "fromX", "fromY", "toX", "toY")),

            Tool("pc_mouse_scroll",
                "Scroll the mouse wheel vertically and/or horizontally at optional (x, y) coordinates.",
                Obj(new()
                {
                    ["deltaY"] = Prop("integer", "Vertical wheel notches (positive = up, negative = down, e.g. -3 scrolls down)."),
                    ["deltaX"] = Prop("integer", "Horizontal wheel notches (positive = right, negative = left)."),
                    ["x"] = Prop("integer", "Optional X coordinate to move to before scrolling."),
                    ["y"] = Prop("integer", "Optional Y coordinate to move to before scrolling.")
                })),

            Tool("pc_type_text",
                "Type Unicode text into the currently focused window using keyboard input.",
                Obj(new()
                {
                    ["text"] = Prop("string", "Text to type (supports newlines and tabs)."),
                    ["delayMs"] = Prop("integer", "Optional per-character delay in ms (default 0)."),
                    ["pressEnter"] = Prop("boolean", "Press Enter after typing the text (default false).")
                }, "text")),

            Tool("pc_key_press",
                "Press, hold, or release a single keyboard key (e.g. enter, tab, esc, backspace, delete, up, down, left, right, f1..f12, win, a..z).",
                Obj(new()
                {
                    ["key"] = Prop("string", "Key name (e.g. enter, tab, escape, f5, a, left, win)."),
                    ["action"] = Prop("string", "tap (default), down, or up."),
                    ["repeat"] = Prop("integer", "Repeat count for tap (1..50, default 1).")
                }, "key")),

            Tool("pc_hotkey",
                "Press a keyboard shortcut combination, holding modifier keys and tapping the final key (e.g. [\"ctrl\", \"c\"], [\"alt\", \"tab\"], [\"win\", \"r\"]).",
                Obj(new()
                {
                    ["keys"] = ArrayProp("Ordered list of keys, e.g. [\"ctrl\", \"shift\", \"s\"].")
                }, "keys")),

            Tool("pc_list_windows",
                "List visible top-level Windows applications with hwnd, title, processName, bounds, and state.",
                Obj(new()
                {
                    ["includeMinimized"] = Prop("boolean", "Include minimized windows (default true).")
                })),

            Tool("pc_focus_window",
                "Restore (if minimized) and bring a window to the foreground by hwnd, titleContains, or processName.",
                Obj(new()
                {
                    ["hwnd"] = Prop("integer", "Window handle from pc_list_windows."),
                    ["titleContains"] = Prop("string", "Case-insensitive substring of the window title."),
                    ["processName"] = Prop("string", "Process name (e.g. notepad, Code, chrome).")
                })),

            Tool("pc_wait",
                "Wait for a specified number of milliseconds (10..10000) for UI transitions or app launches.",
                Obj(new()
                {
                    ["ms"] = Prop("integer", "Milliseconds to wait (default 500).")
                }))
        };
    }

    private static JsonObject Tool(string name, string description, JsonObject schema) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = schema
    };

    private static JsonObject Obj(Dictionary<string, JsonObject> props, params string[] required)
    {
        var propsObj = new JsonObject();
        foreach (var kv in props)
            propsObj[kv.Key] = kv.Value;

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = propsObj
        };

        if (required.Length > 0)
        {
            var reqArr = new JsonArray();
            foreach (var r in required)
                reqArr.Add(r);
            schema["required"] = reqArr;
        }

        return schema;
    }

    private static JsonObject Prop(string type, string description) => new()
    {
        ["type"] = type,
        ["description"] = description
    };

    private static JsonObject ArrayProp(string description) => new()
    {
        ["type"] = "array",
        ["items"] = new JsonObject { ["type"] = "string" },
        ["description"] = description
    };

    private static JsonObject MakeResult(JsonNode id, JsonNode result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["result"] = result
    };

    private static JsonObject MakeError(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message
        }
    };

    private static void WriteJson(StreamWriter writer, JsonNode node)
    {
        writer.WriteLine(node.ToJsonString());
    }
}
