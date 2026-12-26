# Polaris

Polaris 将长任务的方向复核、任务执行和桌面操作分成三个可以独立使用的项目。

| 目录 | 职责 | 开发分支 |
| --- | --- | --- |
| [core](https://github.com/zzpzz009/Polaris/tree/core) | 项目记忆、接续与方向复核规则 | `core` |
| [platform](https://github.com/zzpzz009/Polaris/tree/platform) | 事件、任务调度、执行与回执 | `platform` |
| [frontend](https://github.com/zzpzz009/Polaris/tree/frontend) | Windows 桌面工作台，承载原生客户端并汇总通知 | `frontend` |

三个目录共享版本入口，运行时各自独立。工作台目前使用本地客户端事件，尚未对接中台状态接口。

## 获取源码

```sh
git clone --recurse-submodules https://github.com/zzpzz009/Polaris.git
cd Polaris
```

`main` 通过 Git 子模块固定三个版本。克隆后默认检出固定提交。开发时在对应目录切换到同名分支，例如 `git -C frontend switch frontend`。只需要中台时，直接克隆该分支。

```sh
git clone --single-branch --branch platform https://github.com/zzpzz009/Polaris.git
```

## 独立开发

在一个子目录提交和推送，只会更新对应分支。以工作台为例，先在 `frontend` 中提交更改，再从根目录运行以下命令。

```sh
git -C frontend push origin frontend
git add -- frontend
git commit -m "更新工作台版本" -- frontend
git push origin main
```

后三步用于更新总仓库固定的版本。单独开发时可以暂缓。要在总仓库回退某个组件，仅将该组件的指针改到已发布的旧提交，保留其余两个版本。

## 来源

中台基于 [Agent Autoloop](https://github.com/KKKKhazix/agent-autoloop) v1.12.1，保留其 MIT 许可与原作者署名。部署时使用 `platform` 分支，并独立管理运行配置、凭据和队列。
