# 多阶段构建：SDK 镜像负责编译发布，运行时镜像只包含发布产物。

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

# 先只复制项目文件与共享构建配置，让 dotnet restore 的结果可以被缓存。
COPY src/Directory.Build.props ./
COPY src/stylecop.ruleset ./
COPY src/MVCBlog.Web/MVCBlog.Web.csproj MVCBlog.Web/
COPY src/MVCBlog.Business/MVCBlog.Business.csproj MVCBlog.Business/
COPY src/MVCBlog.Data/MVCBlog.Data.csproj MVCBlog.Data/
COPY src/MVCBlog.Localization/MVCBlog.Localization.csproj MVCBlog.Localization/
RUN dotnet restore MVCBlog.Web/MVCBlog.Web.csproj

COPY src/ ./
RUN dotnet publish MVCBlog.Web/MVCBlog.Web.csproj -c "$BUILD_CONFIGURATION" --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app

ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_URLS=http://+:8080 \
    DOTNET_RUNNING_IN_CONTAINER=true

EXPOSE 8080

COPY --from=build /app/publish ./

# 应用会把日志与 DataProtection 密钥写到工作目录下的相对路径，先创建并交由镜像自带的非 root 用户持有。
RUN mkdir -p Logs/Errors DataEncrpytionKeys \
    && chown -R "$APP_UID" Logs DataEncrpytionKeys

USER $APP_UID

ENTRYPOINT ["dotnet", "MVCBlog.Web.dll"]
