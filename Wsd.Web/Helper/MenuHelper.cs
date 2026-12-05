using System;
using System.Collections.Generic;
using System.Linq;

namespace Wsd.Web.Helper
{
    /// <summary>
    /// 侧边栏菜单节点。
    /// 菜单是固定结构（不像上一代系统做成数据库表），因为这套系统的功能边界很清楚：
    /// 加页面才改代码，没必要为一个二级菜单再维护三张表 + 权限矩阵。
    /// 权限用角色粗粒度控制：系统设置类菜单只对管理员显示。
    /// </summary>
    public class MenuNode
    {
        public string Name { get; set; }

        public string Icon { get; set; }

        public string Url { get; set; }

        public bool AdminOnly { get; set; }

        public List<MenuNode> Children { get; set; }

        public bool IsActive { get; set; }

        public MenuNode()
        {
            Children = new List<MenuNode>();
        }
    }

    /// <summary>
    /// 按当前路由生成菜单树，并标记哪个节点是激活状态。
    /// </summary>
    public static class MenuHelper
    {
        public static List<MenuNode> Build(string controller, string action, bool isAdmin)
        {
            var all = new List<MenuNode>
            {
                new MenuNode
                {
                    Name = "监控中心", Icon = "bi-speedometer2",
                    Children = new List<MenuNode>
                    {
                        new MenuNode { Name = "实时监控", Icon = "bi-broadcast", Url = "/Home/Index" },
                        new MenuNode { Name = "实时数据", Icon = "bi-table", Url = "/Data/Realtime" }
                    }
                },
                new MenuNode
                {
                    Name = "数据报表", Icon = "bi-clipboard-data",
                    Children = new List<MenuNode>
                    {
                        new MenuNode { Name = "历史数据", Icon = "bi-clock-history", Url = "/History/Index" },
                        new MenuNode { Name = "下发记录", Icon = "bi-send", Url = "/Command/Index" }
                    }
                },
                new MenuNode
                {
                    Name = "设备配置", Icon = "bi-cpu",
                    Children = new List<MenuNode>
                    {
                        new MenuNode { Name = "设备管理", Icon = "bi-hdd-network", Url = "/Device/Index" },
                        new MenuNode { Name = "设备型号", Icon = "bi-tags", Url = "/DeviceModel/Index" },
                        new MenuNode { Name = "区域管理", Icon = "bi-diagram-3", Url = "/Device/Areas" }
                    }
                },
                new MenuNode
                {
                    Name = "系统设置", Icon = "bi-gear", AdminOnly = true,
                    Children = new List<MenuNode>
                    {
                        new MenuNode { Name = "参数配置", Icon = "bi-sliders2", Url = "/System/Index", AdminOnly = true },
                        new MenuNode { Name = "用户管理", Icon = "bi-people", Url = "/System/Users", AdminOnly = true },
                        new MenuNode { Name = "操作日志", Icon = "bi-journal-code", Url = "/System/Logs", AdminOnly = true },
                        new MenuNode { Name = "运行自检", Icon = "bi-heart-pulse", Url = "/System/Health", AdminOnly = true }
                    }
                }
            };

            // 接口文档：匿名页面，所有角色都能看，放最后当独立入口
            all.Add(new MenuNode { Name = "接口文档", Icon = "bi-braces", Url = "/swagger" });

            var result = new List<MenuNode>();

            // 先判断"当前页是否就是某个菜单项本身"。
            // 是的话只有那一项亮；不是（新增/编辑/明细等非菜单页）才按列表页兜底点亮。
            bool exactHit = false;

            foreach (var group in all)
            {
                foreach (var child in group.Children)
                {
                    if (IsExactMatch(child.Url, controller, action)) { exactHit = true; break; }
                }
                if (exactHit) break;
            }

            foreach (var group in all)
            {
                if (group.AdminOnly && !isAdmin) continue;

                // 分类本身没有页面，激活状态看子项
                bool groupActive = false;

                foreach (var child in group.Children)
                {
                    if (child.AdminOnly && !isAdmin) continue;

                    child.IsActive = IsMatch(child.Url, controller, action, exactHit);
                    if (child.IsActive) groupActive = true;
                }

                group.Children = group.Children.Where(c => !(c.AdminOnly && !isAdmin)).ToList();
                if (group.Children.Count == 0) continue;

                group.IsActive = groupActive;
                result.Add(group);
            }

            return result;
        }

        /// <summary>当前页面是否命中菜单地址。同一控制器下的新增/编辑页也点亮父菜单。</summary>
        private static bool IsMatch(string url, string controller, string action, bool exactHit)
        {
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(controller)) return false;

            var parts = url.TrimStart('/').Split('/');
            if (parts.Length < 2) return false;

            string menuController = parts[0];
            string menuAction = parts[1];

            if (!string.Equals(menuController, controller, StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(menuAction, action, StringComparison.OrdinalIgnoreCase)) return true;

            // 当前页已经精确命中某个菜单项时，其余同控制器的项一律不亮。
            // 否则 /Device/Areas 会把 /Device/Index（menuAction == "Index"）也点亮，
            // 表现为"点区域管理，设备管理也高亮"。
            if (exactHit) return false;

            // 明细页/编辑页归到列表菜单：Device/Create、Device/Edit → 设备管理
            return string.Equals(menuAction, "Index", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>是否精确命中（控制器与动作都相同），用来决定要不要走"列表页兜底"。</summary>
        private static bool IsExactMatch(string url, string controller, string action)
        {
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(controller)) return false;

            var parts = url.TrimStart('/').Split('/');
            if (parts.Length < 2) return false;

            return string.Equals(parts[0], controller, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(parts[1], action, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>面包屑：返回「分组名 / 页面名」。</summary>
        public static string BuildCrumb(List<MenuNode> menus, out string group, out string page, out string groupUrl)
        {
            group = "";
            page = "";
            groupUrl = "";

            if (menus == null) return "";

            foreach (var node in menus)
            {
                foreach (var child in node.Children)
                {
                    if (!child.IsActive) continue;
                    group = node.Name;
                    page = child.Name;
                    groupUrl = "";
                    return node.Name + " / " + child.Name;
                }
            }

            return "";
        }
    }
}
