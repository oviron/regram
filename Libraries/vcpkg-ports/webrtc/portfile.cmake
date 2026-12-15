# Prebuilt: webrtc is built from the UnigramDev/webrtc-uwp fork by the scripts in UnigramDev/deps
# and published as release archives there. Building it from source needs depot_tools, a ~1.5 hour
# sync and ~20 GB of disk, for a result that changes a few times a year.
#
# Headers and libraries are separate archives so that a build downloads only the configuration it
# links: the two libraries are 230 MB and 157 MB compressed, against 19 MB of headers shared by all.

vcpkg_check_linkage(ONLY_STATIC_LIBRARY)

set(WEBRTC_HEADERS_SHA512 2e4bb18473ac81faaae6d8f47f0a2c332ddf6d57a3f2d65bf81a332f014823a8b5b35f23b086ac0450cd29567fd93fd560eef86b29153e03917ebcfd1cf84c62)

# -uwp triplets link the winuwp build, -windows ones the desktop build of the same checkout.
if(VCPKG_CMAKE_SYSTEM_NAME STREQUAL "WindowsStore")
    set(WEBRTC_TARGET "uwp")
else()
    set(WEBRTC_TARGET "windows")
endif()

if(WEBRTC_TARGET STREQUAL "uwp" AND VCPKG_TARGET_ARCHITECTURE STREQUAL "x64")
    set(WEBRTC_RELEASE_SHA512 47a46e54142982cd839a46096d32a75da724dd05b6c18fc1e01b9ffd223aa7c9856d7edefe6c3ab57759682f804be42017d46ef0ba57c2c39248b6e348215d5a)
    set(WEBRTC_DEBUG_SHA512 70a5d645104d83c93d81d022b33df62206a560c4fd47893f6653b78d1422b4ccb8a4d47a6d047206541546d327efba89d7df0533837aef10fdc01fe0fc5373ff)
elseif(WEBRTC_TARGET STREQUAL "uwp" AND VCPKG_TARGET_ARCHITECTURE STREQUAL "arm64")
    set(WEBRTC_RELEASE_SHA512 e0f6a9db956c79ab84b05cee2f3569b4a858d5ae2b76ec6da4e6db76a2442e751372c396ed599d5860f51fa4a5a70ea35872494b07a3b1c54b98df9234b8dd21)
    set(WEBRTC_DEBUG_SHA512 7d40facb0ff61434d813f5c297f232c0c43a4a147832498953a05b39bebe2eba280d1d6a26745234f3558fad89a69b005548065b1a9535dda63e0c8817f0c9ae)
elseif(WEBRTC_TARGET STREQUAL "windows" AND VCPKG_TARGET_ARCHITECTURE STREQUAL "x64")
    set(WEBRTC_RELEASE_SHA512 dd69f96e6e1aa52d38b0354575fcc6947f65979b09475470cb5279d40504f03a93d1a20ec752f779a5a15f23b83ee254d1b31e87b2aef5788ca03382bfa727dc)
    set(WEBRTC_DEBUG_SHA512 d37225b32344abec16efde310dbce643a603a05359bceecc188858f1bceda0683530fade89435c56c0cf9005335d992ed876490e4bd1dd8bbd2aba2af573d40f)
elseif(WEBRTC_TARGET STREQUAL "windows" AND VCPKG_TARGET_ARCHITECTURE STREQUAL "arm64")
    set(WEBRTC_RELEASE_SHA512 ef3d1f2013c0791396299960574395b1f137007c7b7ede119db70b174221da28b4cd1310ecef258696d754ee2da78e5777f79e31a1b7935e443536fd58481e73)
    set(WEBRTC_DEBUG_SHA512 51cd1f21ee13359db745c9f5413391741bfee2969b6a95d83ac20d1118ef899b7815f3172925971cc26213deb57bf18b02abe2c69a3f15c9166f0601e2387880)
else()
    message(FATAL_ERROR "webrtc: no prebuilt archive for ${VCPKG_TARGET_ARCHITECTURE}-${WEBRTC_TARGET}")
endif()

set(WEBRTC_BASE_URL "https://github.com/UnigramDev/deps/releases/download/webrtc-${VERSION}-1")

vcpkg_download_distfile(HEADERS_ARCHIVE
    URLS "${WEBRTC_BASE_URL}/webrtc-${VERSION}-headers.zip"
    FILENAME "webrtc-${VERSION}-headers.zip"
    SHA512 "${WEBRTC_HEADERS_SHA512}"
)
vcpkg_extract_source_archive(HEADERS_PATH ARCHIVE "${HEADERS_ARCHIVE}" NO_REMOVE_ONE_LEVEL)
file(COPY "${HEADERS_PATH}/include" DESTINATION "${CURRENT_PACKAGES_DIR}")

# The three include roots the projects used to pass by hand -- the checkout root, abseil-cpp and
# libyuv/include -- are collapsed into this one directory by the packaging script.

if(NOT VCPKG_BUILD_TYPE STREQUAL "debug")
    vcpkg_download_distfile(RELEASE_ARCHIVE
        URLS "${WEBRTC_BASE_URL}/webrtc-${VERSION}-${VCPKG_TARGET_ARCHITECTURE}-${WEBRTC_TARGET}-release.zip"
        FILENAME "webrtc-${VERSION}-${VCPKG_TARGET_ARCHITECTURE}-${WEBRTC_TARGET}-release.zip"
        SHA512 "${WEBRTC_RELEASE_SHA512}"
    )
    vcpkg_extract_source_archive(RELEASE_PATH ARCHIVE "${RELEASE_ARCHIVE}" NO_REMOVE_ONE_LEVEL)
    file(COPY "${RELEASE_PATH}/lib" DESTINATION "${CURRENT_PACKAGES_DIR}")
endif()

if(NOT VCPKG_BUILD_TYPE STREQUAL "release")
    vcpkg_download_distfile(DEBUG_ARCHIVE
        URLS "${WEBRTC_BASE_URL}/webrtc-${VERSION}-${VCPKG_TARGET_ARCHITECTURE}-${WEBRTC_TARGET}-debug.zip"
        FILENAME "webrtc-${VERSION}-${VCPKG_TARGET_ARCHITECTURE}-${WEBRTC_TARGET}-debug.zip"
        SHA512 "${WEBRTC_DEBUG_SHA512}"
    )
    vcpkg_extract_source_archive(DEBUG_PATH ARCHIVE "${DEBUG_ARCHIVE}" NO_REMOVE_ONE_LEVEL)
    file(COPY "${DEBUG_PATH}/lib" DESTINATION "${CURRENT_PACKAGES_DIR}/debug")
endif()

vcpkg_install_copyright(FILE_LIST "${HEADERS_PATH}/LICENSE")
