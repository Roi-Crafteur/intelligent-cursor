// swift-tools-version:5.10
import PackageDescription

let package = Package(
    name: "IntelligentCursor",
    platforms: [.macOS(.v14)],
    targets: [
        .executableTarget(
            name: "IntelligentCursor",
            path: "Sources/IntelligentCursor"
        )
    ]
)
