#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""
温湿度监控平台 · 上报模拟器
===========================

现场硬件没到位时，用这个脚本模拟 N 台温湿度屏往平台发数据，验证整条链路：
上报 → 实时看板 → 报警 → 历史 → 导出。

用法：

    # 模拟 1 台（编号 1），每 5 秒一包，温湿度随机
    python simulate_report.py

    # 模拟 100 台，每 10 秒一包，其中每 10 台有 1 台故意超温（用来触发报警）
    python simulate_report.py --devices 100 --interval 10 --alarm-every 10

    # 只发一包就退出（快速验证接口是否通）
    python simulate_report.py --once
"""

import argparse
import json
import random
import sys
import time
import urllib.error
import urllib.request

_OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def build_payload(start_no, count, alarm_every):
    items = []

    for index in range(count):
        no = str(start_no + index)

        if alarm_every > 0 and index % alarm_every == 0:
            temp = round(random.uniform(32.0, 38.0), 1)      # 超上限（默认 30℃）
        else:
            temp = round(random.uniform(20.0, 28.0), 1)

        humi = round(random.uniform(40.0, 65.0), 1)

        items.append({'BN': no, 'DT': '3', 'V': temp})
        items.append({'BN': no, 'DT': '4', 'V': humi})

    return items


def post(url, items):
    body = json.dumps(items, ensure_ascii=False, separators=(',', ':')).encode('utf-8')
    request = urllib.request.Request(
        url, data=body, method='POST',
        headers={'Content-Type': 'application/json', 'Content-Length': str(len(body))})

    with _OPENER.open(request, timeout=10) as response:
        return response.read().decode('utf-8', 'ignore')


def main():
    parser = argparse.ArgumentParser(description='温湿度平台上报模拟器')
    parser.add_argument('--server', default='http://127.0.0.1:8090', help='平台地址')
    parser.add_argument('--devices', type=int, default=1, help='模拟设备数')
    parser.add_argument('--start', type=int, default=1, help='起始设备编号')
    parser.add_argument('--interval', type=int, default=5, help='上报间隔（秒）')
    parser.add_argument('--alarm-every', type=int, default=0, help='每 N 台制造一台超温，0 = 不制造')
    parser.add_argument('--once', action='store_true', help='只发一包就退出')
    args = parser.parse_args()

    url = args.server.rstrip('/') + '/BoxData'
    print('目标：%s，模拟 %d 台设备，间隔 %d 秒' % (url, args.devices, args.interval))
    print('提示：设备编号未登记时，平台会按参数自动建档（设备名「监测点+编号」）')
    print()

    round_no = 0

    while True:
        round_no += 1
        items = build_payload(args.start, args.devices, args.alarm_every)

        try:
            text = post(url, items)
            status = '成功' if '0x00' in text else '被拒绝（%r）' % text.strip()[:20]
            print('第 %d 包：%d 个数据点 → %s' % (round_no, len(items), status))
        except urllib.error.HTTPError as exc:
            print('第 %d 包失败：HTTP %s %s' % (round_no, exc.code, exc.reason))
        except Exception as exc:
            print('第 %d 包异常：%s' % (round_no, exc))

        if args.once:
            break

        time.sleep(max(1, args.interval))


if __name__ == '__main__':
    try:
        main()
    except KeyboardInterrupt:
        print('\n已停止。')
