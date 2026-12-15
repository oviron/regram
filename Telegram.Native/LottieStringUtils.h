#pragma once

#include <string>

#include <gzip/utils.hpp>
#include <zlib.h>

inline std::string DecompressFromFile(winrt::hstring filePath)
{
    FILE* file = _wfopen(filePath.c_str(), L"rb");
    if (file == NULL)
    {
        return "";
    }

    fseek(file, 0, SEEK_END);
    size_t length = ftell(file);
    fseek(file, 0, SEEK_SET);
    char* buffer = (char*)malloc(length);
    fread(buffer, 1, length, file);
    fclose(file);

    std::string data;

    bool compressed = gzip::is_compressed(buffer, length);
    if (compressed)
    {
        // Not gzip::decompress, which reads the error message zlib leaves null when it runs out of memory.
        z_stream stream = {};
        if (inflateInit2(&stream, 15 + 32) == Z_OK)
        {
            stream.next_in = reinterpret_cast<Bytef*>(buffer);
            stream.avail_in = static_cast<uInt>(length);

            int ret;
            do
            {
                data.resize(stream.total_out + 2 * length);
                stream.next_out = reinterpret_cast<Bytef*>(data.data() + stream.total_out);
                stream.avail_out = static_cast<uInt>(2 * length);

                ret = inflate(&stream, Z_FINISH);
            } while ((ret == Z_OK || ret == Z_BUF_ERROR) && stream.avail_out == 0);

            data.resize(ret == Z_STREAM_END || ret == Z_OK || ret == Z_BUF_ERROR ? stream.total_out : 0);
            inflateEnd(&stream);
        }
    }
    else
    {
        data = std::string(buffer, length);
    }

    free(buffer);
    return data;
}
