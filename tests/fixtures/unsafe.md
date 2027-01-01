# 安全测试

[危险链接](javascript:window.__xss=1)

[实体链接](&#106;avascript:window.__xss=1)

[数据链接](data:text/html,<script>window.__xss=1</script>)

[正常链接](https://example.com/a?x=1&y=2 "正常标题")

[本地链接](./other.md)

[页内链接](#到这里)

<img src=x onerror="window.__xss=1">

<script>window.__xss=1</script>

<iframe src="javascript:window.__xss=1"></iframe>

![坏图](javascript:window.__xss=1)

![SVG 图](data:image/svg+xml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIG9uZmlyZT0id2luZG93Ll9feHNzPTEiPjwvc3ZnPg==)

![好图](data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl2nS8AAAAASUVORK5CYII=)

## 到这里

测试完成。
