using System;
using System.Collections.Generic;

namespace DeskFolder
{
    // 설정 파일(config.xml)에 저장되는 데이터. XmlSerializer를 쓰므로 public 필드로 둔다.
    public class AppConfig
    {
        public int Version = 1;
        public bool MoveShortcutsOnDrop = true;   // 바탕화면 바로가기를 넣을 때 원본을 옮김(바탕화면 정리)
        public bool SingleClickLaunch = false;    // 한 번 클릭으로 실행
        public bool FirstRunDone = false;
        public List<FolderData> Folders = new List<FolderData>();
    }

    public class FolderData
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string Name = "새 폴더";
        public int X = 200;
        public int Y = 200;
        public int Width = 380;          // 펼친 상태 크기(픽셀)
        public int Height = 300;
        public bool Collapsed = false;   // 접힌 상태(갤럭시 폴더 아이콘 모양)
        public bool AutoCollapse = false;        // 다른 곳 클릭 시 자동으로 접기
        public bool CollapseAfterLaunch = false; // 앱 실행 후 자동으로 접기
        public bool TopMost = false;             // 항상 위
        public bool AttachToDesktop = true;      // 바탕화면에 붙이기(Win+D에도 보이기)
        public bool Locked = false;              // 위치·크기 잠금
        public bool HoverExpand = false;         // 마우스를 올리면 펼치기(벗어나면 접기)
        public bool AutoSortByUse = false;       // 자주 쓰는 순으로 자동 정렬
        public int ColorArgb = unchecked((int)0xFF26282E);
        public int Opacity = 85;                 // 배경 불투명도(%)
        public int IconSize = 48;
        public List<ItemData> Items = new List<ItemData>();
    }

    public class ItemData
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string Name = "";
        public string Path = "";          // 실행할 파일(보관함의 .lnk/.url 또는 원본 경로)
        public bool Owned = false;        // true면 Path 파일이 앱 보관함(Shortcuts 폴더)에 있음
        public string OriginalPath = "";  // 처음 넣을 때의 원래 위치
        public string IconPath = "";      // 직접 고른 아이콘(그림 파일 또는 프로그램). 비어 있으면 기본 아이콘
        public int LaunchCount = 0;       // 실행 횟수
        public DateTime LastLaunch = DateTime.MinValue; // 마지막 실행 시각
    }
}
