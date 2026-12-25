# MVCBlog

Blog engine based on ASP.NET MVC Core 11 and Twitter Bootstrap 4

See this blog post for details:  
[www.palmmedia.de/Blog/2013/9/6/aspnet-mvc-4-blog-engine-based-on-twitter-bootstrap](https://www.palmmedia.de/Blog/2013/9/9/aspnet-mvc-4-blog-engine-based-on-twitter-bootstrap)

Author: Daniel Palme  
Blog: [www.palmmedia.de](https://www.palmmedia.de)  
Twitter: [@danielpalme](https://twitter.com/danielpalme)

## Getting started

1. Open [appsettings.json](src/MVCBlog.Web/appsettings.json) and adjust the settings to your needs.
2. Start the project `MVCBlog.Web`
3. Register a new user account
4. Disable `newUsersCanRegister` in [appsettings.json](src/MVCBlog.Web/appsettings.json) to prevent that everyone can register a new account
5. Start blogging 

---

## 二次开发说明（2026-12-25）

本仓库基于 [danielpalme/MVCBlog](https://github.com/danielpalme/MVCBlog)（Apache-2.0）二次开发，原项目的部署与使用方式保持不变。以下为本次新增的能力与验证方式。

### 新增能力一览

| 能力 | 说明 |
| --- | --- |
| Redis 缓存层 | 匿名访问的博客列表与文章详情走缓存：列表按 tag、分页维度分别缓存，文章按 permalink 缓存；文章 / 评论 / 附件写命令成功后通过版本号失效；查不到的结果做短时负缓存；缓存未命中时用 Redis 分布式锁只放一个请求回源（防击穿） |
| Web API + JWT | `POST /api/auth/token` 用账号密码换取 JWT；`/api/auth/me` 返回当前用户；`/api/blog-entries` 提供匿名只读接口与 JWT 保护的增删改、草稿读取接口；写接口复用现有业务命令处理器（含唯一校验、标签去重、缓存失效） |
| 可观测性 | Serilog 增加 Seq sink（配置 `Seq:ServerUrl` 后启用）；记录请求日志、缓存命中 / 回源 / 失效日志及 Redis 异常 |
| 容器化 | 多阶段 `Dockerfile`（SDK 编译发布 → ASP.NET 运行时镜像，使用镜像自带的非 root 用户）；`docker-compose.yml` 一键启动 web + SQL Server 2022 + Redis 7 + Seq |
| 集成测试 | 新增 `tests/MVCBlog.Web.IntegrationTests`：`WebApplicationFactory` 启动完整应用，Testcontainers 启动真实 SQL Server 2022 与 Redis 7 容器；覆盖迁移、缓存行为、API 鉴权与状态码、模型校验、缓存一致性等 |
| CI | `.github/workflows/ci.yml`：ubuntu-latest 上还原、Release 构建、单元测试、集成测试（GitHub 托管 runner 自带 Docker） |

### 配置项

配置仍来自 `src/MVCBlog.Web/appsettings.json`，可用环境变量覆盖（层级用 `__` 分隔）。

| 配置键 | 作用 | 默认值 |
| --- | --- | --- |
| `ConnectionStrings:Redis` | Redis 连接串；留空时退回进程内 `MemoryCache`，本地零依赖即可启动 | 空 |
| `Caching:ListTimeToLive` / `EntryTimeToLive` / `NotFoundTimeToLive` | 列表 / 详情 / 负缓存 TTL | 2 分钟 / 5 分钟 / 30 秒 |
| `Caching:LockTimeout` / `LockWaitTimeout` / `LockPollInterval` | 回源互斥锁的持有时长、等待时长与轮询间隔 | 5s / 2s / 50ms |
| `Jwt:Key` | JWT 签名密钥（至少 32 字节）；未配置时启动会生成临时密钥，重启后旧令牌失效 | 空 |
| `Jwt:Issuer` / `Jwt:Audience` / `Jwt:ExpiresMinutes` | 签发者、受众与访问令牌有效期 | `MVCBlog` / `MVCBlog.Api` / 60 |
| `Seq:ServerUrl` / `Seq:ApiKey` | Seq 地址与 API Key；ServerUrl 为空时不写 Seq | 空 |
| `MailSettings:sendMails` | 是否真实发送邮件 | `true`（compose 中设为 `false`） |

### 缓存设计

- **键**：`blog:list:v{version}:s{skip}:t{top}:tag={tag}` 与 `blog:entry:v{version}:{permalink}`，版本号分别存放在 `blog:list:version`、`blog:entry:version`。
- **失效**：`CacheInvalidatingCommandHandlerDecorator` 在业务命令执行成功后自增对应版本号。版本号一变，旧键不再被访问，到期后自然淘汰，无需扫描删除。装饰的命令包括文章增删改、评论增删、附件增删；浏览计数命令不装饰，避免每次浏览都使详情缓存失效。
- **防击穿**：`GetOrCreateVersionedAsync` 未命中时使用 `lock:{cacheKey}` 分布式锁，只允许一个请求回源数据库，其余请求短暂等待后重新读缓存。
- **防穿透**：查不到的 permalink 写入 30 秒负缓存（`CacheEntry<T>.HasValue == false`）。
- **降级**：`ResilientCacheService` 把 Redis 超时 / 连接异常当作缓存未命中或空操作，Redis 不可用时页面仍由 SQL Server 提供；Redis 连接串为空时不接入 Redis。
- **一致性**：缓存在命令成功之后失效。若命令已提交而版本号自增失败，旧数据会保留到 TTL 到期，这是当前设计的已知窗口。
- 已登录用户的后台管理页面不走缓存；只有匿名访问的博客页面使用缓存。

### Web API

| 方法与路径 | 鉴权 | 说明 |
| --- | --- | --- |
| `POST /api/auth/token` | 匿名 | 请求体 `{ "userName": "用户名或邮箱", "password": "..." }`，返回 `accessToken`、`tokenType`、`expiresIn`、`expiresAt` |
| `GET /api/auth/me` | JWT | 当前用户信息 |
| `GET /api/blog-entries?page=&pageSize=&tag=&search=` | 匿名 | 已发布文章分页列表；`page` 从 1 开始，`pageSize` 1–50（默认 10），`tag` 精确匹配，`search` 按空格分词、对标题逐词包含匹配 |
| `GET /api/blog-entries/manage?...` | JWT | 含草稿的分页列表，查询参数同上 |
| `GET /api/blog-entries/{id}` | 匿名 | 已发布文章详情；草稿或不存在的 id 返回 404 |
| `GET /api/blog-entries/manage/{id}` | JWT | 文章详情，含草稿 |
| `POST /api/blog-entries` | JWT | 创建文章；`header` 必填（≤150），`shortContent` 必填（≤1500），`content`、`visible`、`publishDate`、`tags` 可选；permalink 由标题生成，标题生成的 permalink 冲突返回 409 |
| `PUT /api/blog-entries/{id}` | JWT | 更新文章；省略 `permalink` 时保留原值 |
| `DELETE /api/blog-entries/{id}` | JWT | 删除文章 |

- JWT 放在请求头 `Authorization: Bearer <token>`；受保护接口未带令牌或令牌无效返回 401。
- API 创建的条目归属于令牌对应的用户。
- 本仓库原有页面与 MVC 行为不变；API 的错误仍然沿用项目现有的 `ProblemDetails` / `ValidationProblemDetails` 响应（模型校验 400、未授权 401、不存在 404、permalink 冲突 409）。

### 测试

```bash
# 单元测试（55 个）
dotnet src/MVCBlog.Business.Test/bin/Release/net11.0/MVCBlog.Business.Test.dll

# 集成测试（36 个，需要本机 Docker）
dotnet tests/MVCBlog.Web.IntegrationTests/bin/Release/net11.0/MVCBlog.Web.IntegrationTests.dll
```

- 集成测试通过 Testcontainers 为测试集合启动一次 SQL Server 2022 与 Redis 7 容器；`WebApplicationFactory` 启动真实应用，应用启动时执行 EF Core 迁移创建测试库；测试结束后由 Testcontainers 的 Ryuk 回收容器。
- 测试隔离：集合内共享数据库，每个写测试用随机标记构造自己的数据并在结束前删除自己创建的文章；缓存断言使用版本号的相对增量、随机标记与独立键，不依赖固定初始值。中间件使用 `Development` 环境、随机端口映射，不触碰本机已有数据库与 Redis。
- 测试项目使用 Microsoft.Testing.Platform，直接运行编译产物即可（也可用 `dotnet test tests/MVCBlog.Web.IntegrationTests/MVCBlog.Web.IntegrationTests.csproj`）。
- 本地实测（Windows 11 + .NET SDK 11.0.100 + Docker Desktop）：Release 构建 0 警告 0 错误；单元测试 55/55 通过；集成测试 36/36 通过（12–23 秒）。

### 容器化运行

```bash
docker compose up -d --build
```

| 服务 | 说明 | 宿主机访问 |
| --- | --- | --- |
| `web` | 应用本身（端口 8080，启动时自动执行数据库迁移） | http://localhost:8080 |
| `seq` | Seq 日志界面 | http://localhost:8082 |
| `sqlserver` | SQL Server 2022（Data 卷持久化） | 仅在 compose 网络内可达 |
| `redis` | Redis 7（AOF 持久化） | 仅在 compose 网络内可达 |

- 可覆盖的环境变量：`WEB_PORT`（默认 8080）、`SEQ_UI_PORT`（默认 8082）、`SQLSERVER_SA_PASSWORD`、`JWT_KEY`。默认密码与 JWT 密钥仅供本地开发。
- `web` 等待 SQL Server 与 Redis 的健康检查通过后启动；DataProtection 密钥保存在 `dataprotection_keys` 卷，容器重建后已签发的登录 Cookie / 令牌仍可解密。
- 清理：`docker compose down`（加 `-v` 会同时删除数据库与 Redis 数据卷）。

### CI

`.github/workflows/ci.yml` 在 push、pull_request 与手动触发时运行：检出 → 安装 .NET SDK `11.0.x` → `dotnet restore` → Release 构建 → 单元测试 → 集成测试。测试项目是 Microsoft.Testing.Platform 控制台程序，直接运行编译产物，无需额外测试工具；集成测试依赖的 Docker 由 `ubuntu-latest` runner 提供，Testcontainers 自动创建并回收 SQL Server / Redis 容器。

> 状态：工作流与本地等价命令已就绪并已在本机通过（Windows）；GitHub 托管 `ubuntu-latest` runner 上同样通过（[Actions 运行记录](https://github.com/yyr7s/mvcblog/actions/runs/51804422190)，2026-12-25，55 个单元测试与 36 个集成测试全部成功，所需 Docker 由 runner 自带）。
