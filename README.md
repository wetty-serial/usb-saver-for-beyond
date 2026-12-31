# USB Saver for Beyond

[English](README.en.md)

Bigscreen Beyond 2e のカメラは、誰も見ていない間や負荷が高いときも USB 帯域と処理時間を使い続けます。VRChat の状態に合わせて不要なときにカメラを止め、ファン速度も自動で切り替える Windows アプリです（Bigscreen, Inc. とは無関係の非公式ツールです）。

![USB Saver for Beyond の画面](docs/screen.png)

## 動作環境

- Bigscreen Beyond 2e（動作確認済みの機種はこれのみ）
- Windows 11
- SteamVR および公式の Bigscreen Beyond ユーティリティ
- VRChat
- USB 接続のフェイスカメラ（VIVE Facial Tracker など、任意）

## インストールと初期設定

[Releases](https://github.com/wetty-serial/usb-saver-for-beyond/releases) から `UsbSaverForBeyond-Setup-<version>.exe` をダウンロードして実行します。管理者権限は不要で、他のソフトやランタイムを入れる必要もありません。インストーラは未署名のため、Windows の警告が出た場合は「詳細情報」から「実行」を選びます。

導入後はタスクトレイに常駐します。常駐中に SteamVR を一度起動すると、次からは SteamVR と一緒に起動します。操作画面は 1 つだけで、デスクトップのウィンドウと SteamVR ダッシュボード内のパネルの両方から使えます。ダッシュボードではコントローラーのレーザーで操作できます。表示言語は日本語版 Windows で日本語、それ以外で英語になります。

ファン制御は導入直後から動きます。カメラの切り替えを使う場合のみ、アプリ内の「登録」ボタンから 1 回ずつ初期設定を行います。

- フェイスカメラの登録には管理者権限の許可が 1 回必要です。PC 画面側で承認してください。カメラを切り替える小さな補助プログラムが `C:\Program Files\UsbSaverForBeyond` に入ります。SRanipatch 経由で動かしている VIVE Facial Tracker では不要です。
- アイカメラを登録すると公式ユーティリティが一度再起動し、アイトラッキングが 10 秒ほど止まります。カメラを止める仕組みには公式ユーティリティの「指定したアプリの起動中だけアイトラッキングを有効にする」設定を使っています。そのため停止中は公式ユーティリティに VR アプリ待機中と表示されますが、正常な動作です。登録を解除すると元の設定に戻ります。

## 動作

既定では次のように動きます。どのルールもオン・オフでき、数値もすべて変更できます。マイクを使っていないときだけファンを最大速度にするため、会話中は静かに保たれます。

| 状態 | 動作 |
| --- | --- |
| ミュート中・ワールド移動中・AFK・VRChat 未起動 | ファン 100% |
| ワールドに 30 秒以上ひとり | ファン 100%、フェイスカメラ・アイカメラをオフ（誰かが入ると戻る） |
| 基板温度が 5 分以内に上限へ達する見込み | ファン 80% |
| 基板温度 75℃ 以上、またはトラッキング欠け 8% 以上 | フェイスカメラをオフ（最低 5 分間、値が回復するまで） |
| 上記以外 | ファン 60% |

フレーム落ちが 20% を超えると、過負荷で止める設定のカメラ（既定ではフェイスカメラ）を 40 秒ほど止めて前後を比べます。2 回続けて改善したときだけ停止を維持し、変化がなければカメラを戻します。

ファンとカメラは手動でも切り替えられます。アプリまたは SteamVR を終了すると、カメラはオンに戻り、ファンは公式ユーティリティで設定していた速度に戻ります。

## 更新とアンインストール

新しいバージョンが出ると、「アプリ設定」タブに「更新」ボタンが表示されます。更新しても設定は引き継がれます。

アンインストールは Windows の「設定」→「アプリ」→「インストールされているアプリ」から行います。カメラの初期設定も一緒に解除されます。設定ファイルは `%APPDATA%\UsbSaverForBeyond` に残ります。

## ビルド

[.NET 10 SDK](https://dotnet.microsoft.com/download) と [Inno Setup 6](https://jrsoftware.org/isdl.php) が必要です。

```powershell
dotnet test tests
.\build.ps1
```

`dotnet test tests` は実機に触れずにテストを実行します。`.\build.ps1` で `dist\` にインストーラが作成されます。

## 不具合報告・ライセンス

不具合報告は GitHub Issues で受け付けていますが、返信できない場合があります。プルリクエストは受け付けていません。

ライセンスは GPL-3.0（[LICENSE](LICENSE)）です。同梱の `openvr_api.dll` は Valve による BSD-3-Clause ライセンス（[lib/openvr-LICENSE.txt](lib/openvr-LICENSE.txt)）です。インストーラに含まれる .NET、Vortice.Windows、SharpGenTools のライセンスは [lib/licenses](lib/licenses) にあります。
